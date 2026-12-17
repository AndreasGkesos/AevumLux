using AevumLux.Core.Helpers;
using AevumLux.Core.Models;

namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Sends the requests a single-page app would send to a provider, with the Origin header a browser
/// would add, and judges the answers with <see cref="BrowserAccessRules"/>.
/// </summary>
public sealed class BrowserAccessProbe(HttpClient httpClient)
{
    /// <summary>
    /// A GET, as a browser would send it. With a bearer token the Authorization header makes it
    /// a request that needs a preflight first, which is sent and judged too.
    /// </summary>
    public async Task<List<BrowserAccessCheck>> GetAsync(string name, string url, string origin, string? bearerToken, CancellationToken cancellationToken)
    {
        var checks = new List<BrowserAccessCheck>();
        try
        {
            if (bearerToken is not null)
            {
                var preflight = await PreflightAsync($"{name}: preflight", url, "GET", ["authorization"], origin, cancellationToken);
                checks.Add(preflight);
                if (!preflight.Passed)
                    return checks;   // a browser would not send the request itself
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Origin", origin);
            if (bearerToken is not null)
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearerToken}");
            using var response = await httpClient.SendAsync(request, cancellationToken);
            checks.Add(BrowserAccessRules.CheckAnswer(name, origin, response));
        }
        catch (HttpRequestException ex)
        {
            checks.Add(new BrowserAccessCheck { Name = name, Detail = $"Could not be reached: {ex.Message}" });
        }

        return checks;
    }

    /// <summary>The OPTIONS request a browser sends before a request with another method or an Authorization header.</summary>
    public async Task<BrowserAccessCheck> PreflightAsync(string name, string url, string method, IReadOnlyList<string> headers, string origin, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, url);
            request.Headers.TryAddWithoutValidation("Origin", origin);
            request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", method);
            if (headers.Count > 0)
                request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", string.Join(",", headers));
            using var response = await httpClient.SendAsync(request, cancellationToken);
            return BrowserAccessRules.CheckPreflight(name, origin, method, headers, response);
        }
        catch (HttpRequestException ex)
        {
            return new BrowserAccessCheck { Name = name, Detail = $"Could not be reached: {ex.Message}" };
        }
    }
}
