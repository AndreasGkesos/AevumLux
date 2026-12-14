using System.Net;
using System.Text.RegularExpressions;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.Tests.Integration;

/// <summary>
/// Stands in for the sign-in popup: it does what a person would do on the test server's pages (sign in
/// with the test credentials, press Allow), over plain HTTP, and reports back the way the real popup does.
/// </summary>
public sealed class HeadlessBrowser(string baseUrl) : IAuthorizationRedirectHandler
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() });

    // In a query string, + stands for a space.
    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    /// <summary>The code the person types on the verification page. The device flow shows it on screen, not in the address.</summary>
    public string? UserCode { get; set; }

    /// <summary>Set to refuse to sign in, as a person pressing Cancel would.</summary>
    public bool Decline { get; set; }

    /// <summary>Set to make the server answer a different login than the one AevumLux started: the state comes back changed.</summary>
    public bool TamperState { get; set; }

    /// <summary>Set to behave as a browser that could not start, as WebView2 does when its runtime is missing.</summary>
    public bool FailToStart { get; set; }

    /// <summary>Set to make the redirect name another provider as its issuer (the "iss" of RFC 9207), as a mix-up attack would.</summary>
    public bool TamperIssuer { get; set; }

    /// <summary>Set to sign in with another nonce than the one AevumLux sent, so the ID token carries the wrong one.</summary>
    public bool TamperNonce { get; set; }

    public async Task<Uri> CaptureRedirectAsync(
        Uri authorizeUrl, string redirectUri,
        Action<HttpRequestDetail>? onLoginSubmitted = null, Action? onPageShown = null,
        Action<int>? onAuthorizeResponse = null, Action<string>? onPageFailed = null,
        CancellationToken cancellationToken = default)
    {
        if (FailToStart)
            throw new BrowserUnavailableException("The embedded browser (WebView2) could not start: no runtime.", new InvalidOperationException());

        var page = await _http.GetAsync(authorizeUrl, cancellationToken);
        onAuthorizeResponse?.Invoke((int)page.StatusCode);
        if (!page.IsSuccessStatusCode)
            throw new AuthorizeRequestRejectedException((int)page.StatusCode, await page.Content.ReadAsStringAsync(cancellationToken));

        onPageShown?.Invoke();

        // The login form posts the whole authorize request back, plus the credentials.
        var form = authorizeUrl.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Decode(p[0]), p => Decode(p.Length > 1 ? p[1] : ""));
        form["username"] = "test-user";
        form["password"] = "test-password";
        if (Decline)
            form["decline"] = "1";
        if (TamperNonce && form.ContainsKey("nonce"))
            form["nonce"] = "not-the-nonce-that-was-sent";

        onLoginSubmitted?.Invoke(new HttpRequestDetail { Method = "POST", Url = authorizeUrl.ToString(), Body = string.Join("&", form.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}")) });
        var response = await _http.PostAsync(authorizeUrl, new FormUrlEncodedContent(form), cancellationToken);
        var location = response.Headers.Location ?? throw new InvalidOperationException($"The server did not redirect (HTTP {(int)response.StatusCode}).");
        if (TamperState)
            location = new Uri(Regex.Replace(location.OriginalString, "([?&])state=[^&]*", "$1state=another-login"));
        if (TamperIssuer)
            location = WithAnotherIssuer(location);
        return location;
    }

    /// <summary>The same redirect, naming another provider as its issuer. The answer is in the fragment for the implicit flow and in the query for the others.</summary>
    private static Uri WithAnotherIssuer(Uri location)
    {
        var separator = location.Fragment.Length > 0 ? '#' : '?';
        var text = location.OriginalString;
        var at = text.IndexOf(separator);
        var (before, parameters) = at < 0 ? (text, "") : (text[..at], text[(at + 1)..]);

        var kept = parameters.Split('&', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("iss=")).Append("iss=" + Uri.EscapeDataString("https://another-provider.test"));
        return new Uri(before + separator + string.Join("&", kept));
    }

    /// <summary>The device flow: someone opens the verification page on another device, signs in, and presses Allow.</summary>
    public async Task ShowInteractivePageAsync(Uri url, CancellationToken cancellationToken = default)
    {
        var userCode = UserCode ?? throw new InvalidOperationException("The test did not read the user code from the step.");
        var login = await _http.PostAsync($"{baseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "test-user", ["password"] = "test-password", ["user_code"] = userCode,
        }), cancellationToken);
        var page = await (await _http.GetAsync(new Uri(new Uri(baseUrl), login.Headers.Location!), cancellationToken)).Content.ReadAsStringAsync(cancellationToken);
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        await _http.PostAsync($"{baseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_code"] = userCode, ["decision"] = Decline ? "deny" : "allow", ["__RequestVerificationToken"] = token,
        }), cancellationToken);
    }
}
