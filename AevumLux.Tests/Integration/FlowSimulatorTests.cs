using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace AevumLux.Tests.Integration;

[Collection(TestIdpCollection.Name)]
public class FlowSimulatorTests(TestIdp idp, ITestOutputHelper output) : IDisposable
{
    private readonly Cleanup _cleanup = new();
    private HttpClient? _httpClient;

    private HttpClient _http => _httpClient ??= _cleanup.Track(new HttpClient());

    public void Dispose() => _cleanup.Dispose();

    private HeadlessBrowser Browser(Action<HeadlessBrowser>? set = null)
    {
        var browser = _cleanup.Track(new HeadlessBrowser(idp.BaseUrl));
        set?.Invoke(browser);
        return browser;
    }

    private async Task<(OidcProvider Provider, DiscoveryDocument Discovery)> ProviderAsync(string clientId, string scopes, string redirectUri = "http://localhost:7890/callback")
    {
        var discovery = await new DiscoveryService(_http, NullLogger<DiscoveryService>.Instance).FetchDiscoveryDocumentAsync(idp.BaseUrl);
        return (new OidcProvider { Name = clientId, IssuerUrl = idp.BaseUrl, ClientId = clientId, Scopes = scopes, RedirectUri = redirectUri }, discovery);
    }

    private FlowSimulatorService Simulator(HeadlessBrowser? browser = null) =>
        new(_http, browser ?? Browser(), new TokenValidationService(_http, NullLogger<TokenValidationService>.Instance));

    /// <summary>The steps as the screen ends up showing them: the last version of each step.</summary>
    private async Task<List<FlowStep>> RunAsync(IAsyncEnumerable<FlowStep> flow, HeadlessBrowser? browser = null)
    {
        var steps = new SortedDictionary<int, FlowStep>();
        await foreach (var step in flow)
        {
            steps[step.StepNumber] = step;
            // The device flow tells the person which code to type; the test reads it the same way.
            var code = System.Text.RegularExpressions.Regex.Match(step.Explanation, @"type in this one: ([A-Za-z0-9-]+)");
            if (browser is not null && code.Success)
                browser.UserCode = code.Groups[1].Value;
        }
        foreach (var s in steps.Values)   // shown only when a test fails
            output.WriteLine($"{s.StepNumber} [{s.Status}] {s.Title} | err={s.Error?.ErrorCode} {s.Error?.PlainEnglishExplanation}");
        return [.. steps.Values];
    }

    private static FlowStep First(List<FlowStep> steps, FlowStepStatus status) => steps.First(x => x.Status == status);

    // ---- Client Credentials

    [Fact(Timeout = 30000)]
    public async Task Client_credentials_runs_to_the_end_and_shows_the_token_response()
    {
        var (provider, discovery) = await ProviderAsync("cc-happy-path", "api");

        var steps = await RunAsync(Simulator().SimulateClientCredentialsAsync(provider, discovery, "happy-path-secret"));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        Assert.Contains("client_credentials", steps[0].Request!.Body);
        Assert.Equal(200, steps[^1].Response!.StatusCode);
        Assert.Contains("access_token", steps[^1].Response!.Body);
    }

    [Fact(Timeout = 30000)]
    public async Task A_wrong_client_secret_is_reported_as_invalid_client_with_advice()
    {
        var (provider, discovery) = await ProviderAsync("cc-wrong-secret", "api");

        var steps = await RunAsync(Simulator().SimulateClientCredentialsAsync(provider, discovery, "wrong-secret-on-purpose"));

        var failed = First(steps, FlowStepStatus.Failed);
        Assert.Equal("invalid_client", failed.Error!.ErrorCode);
        Assert.NotEmpty(failed.Error.PlainEnglishExplanation);
        Assert.NotEmpty(failed.Error.ActionableFix);
    }

    // ---- Authorization Code + PKCE

    [Fact(Timeout = 30000)]
    public async Task Authorization_code_runs_to_the_end_and_validates_the_ID_token()
    {
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "openid api offline_access");

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        var authorize = steps[0].Request!.Url;
        Assert.Contains("code_challenge_method=S256", authorize);
        Assert.Contains("state=", authorize);
        Assert.Contains("nonce=", authorize);   // asked for openid, so the ID token is bound to this login
        Assert.Contains("code_verifier=", steps.Single(x => x.Request?.Url.EndsWith("/connect/token") == true).Request!.Body);
        Assert.Contains(steps, x => x.Title == "Client validates the ID token");
    }

    [Fact(Timeout = 30000)]
    public async Task Without_openid_there_is_no_nonce_and_no_ID_token_to_validate()
    {
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "api");

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.DoesNotContain("nonce=", steps[0].Request!.Url);
        Assert.DoesNotContain(steps, x => x.Title == "Client validates the ID token");
    }

    [Fact(Timeout = 30000)]
    public async Task Pressing_Cancel_ends_the_flow_with_access_denied()
    {
        var (provider, discovery) = await ProviderAsync("ac-user-declines", "openid api");
        var browser = Browser(b => b.Decline = true);

        var steps = await RunAsync(Simulator(browser).SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.Equal("access_denied", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
    }

    [Fact(Timeout = 30000)]
    public async Task A_redirect_URI_the_server_does_not_know_fails_the_first_step()
    {
        var (provider, discovery) = await ProviderAsync("ac-wrong-redirect", "api");   // registered for :9999 only

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.Single(steps);
        Assert.Equal("authorize_request_rejected", steps[0].Error!.ErrorCode);
        Assert.Equal(400, steps[0].Response!.StatusCode);
    }

    [Fact(Timeout = 30000)]
    public async Task A_confidential_client_with_its_secret_succeeds_and_without_it_fails()
    {
        var (provider, discovery) = await ProviderAsync("ac-confidential", "api");

        var withSecret = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, "confidential-secret"));
        var withoutSecret = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.All(withSecret, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        Assert.Equal("invalid_client", First(withoutSecret, FlowStepStatus.Failed).Error!.ErrorCode);
    }

    [Fact(Timeout = 30000)]
    public async Task An_ID_token_for_another_audience_fails_the_ID_token_check()
    {
        var (provider, discovery) = await ProviderAsync("ac-wrong-audience", "openid api");

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        var failed = First(steps, FlowStepStatus.Failed);
        Assert.Equal("Client validates the ID token", failed.Title);
        Assert.Equal("invalid_id_token", failed.Error!.ErrorCode);
        Assert.Contains("azp", failed.Error.PlainEnglishExplanation);
    }

    [Fact(Timeout = 30000)]
    public async Task A_redirect_with_another_state_fails_the_redirect_step_and_stops()
    {
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "openid api");

        var steps = await RunAsync(Simulator(Browser(b => b.TamperState = true)).SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.Equal("state_mismatch", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
        Assert.DoesNotContain(steps, x => x.Request?.Url.EndsWith("/connect/token") == true);   // the code is not used
    }

    [Fact(Timeout = 30000)]
    public async Task A_browser_that_cannot_start_is_reported_as_that_and_not_as_a_provider_problem()
    {
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "openid api");

        var steps = await RunAsync(Simulator(Browser(b => b.FailToStart = true)).SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        var failed = First(steps, FlowStepStatus.Failed);
        Assert.Equal("browser_unavailable", failed.Error!.ErrorCode);
        Assert.Contains("WebView2", failed.Error.RawResponse);
        var loginPage = steps.Single(x => x.Title == "Identity provider responds with the login page");
        Assert.Contains("could not start", loginPage.ResponseExplanation);
        Assert.DoesNotContain("closed", loginPage.ResponseExplanation);
    }

    [Fact(Timeout = 30000)]
    public async Task A_redirect_naming_another_issuer_fails_the_redirect_step_and_stops()
    {
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "openid api");

        var steps = await RunAsync(Simulator(Browser(b => b.TamperIssuer = true)).SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.Equal("issuer_mismatch", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
        Assert.DoesNotContain(steps, x => x.Request?.Url.EndsWith("/connect/token") == true);   // the code is not used
    }

    [Fact(Timeout = 30000)]
    public async Task An_ID_token_with_another_nonce_fails_the_ID_token_check()
    {
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "openid api");

        var steps = await RunAsync(Simulator(Browser(b => b.TamperNonce = true)).SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        var failed = First(steps, FlowStepStatus.Failed);
        Assert.Equal("Client validates the ID token", failed.Title);
        Assert.Contains("Nonce", failed.Error!.PlainEnglishExplanation + failed.Explanation + string.Join(" ", failed.Error.LikelyCauses));
    }

    // ---- Refresh Token

    [Fact(Timeout = 30000)]
    public async Task A_refresh_token_from_a_sign_in_gets_new_tokens()
    {
        var refreshToken = await GetRefreshTokenAsync("ac-happy-path");
        var (provider, discovery) = await ProviderAsync("ac-happy-path", "api offline_access");

        var steps = await RunAsync(Simulator().SimulateRefreshTokenAsync(provider, discovery, refreshToken, ""));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        Assert.Contains("refresh_token=", steps[0].Request!.Body);
        Assert.Contains("access_token", steps[^1].Response!.Body);
    }

    [Fact(Timeout = 30000)]
    public async Task An_expired_refresh_token_is_reported_as_invalid_grant()
    {
        var refreshToken = await GetRefreshTokenAsync("rt-expired");
        var (provider, discovery) = await ProviderAsync("rt-expired", "api offline_access");

        var steps = await RunAsync(Simulator().SimulateRefreshTokenAsync(provider, discovery, refreshToken, ""));

        Assert.Equal("invalid_grant", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
    }

    private async Task<string> GetRefreshTokenAsync(string clientId)
    {
        using var client = new IdpClient(idp.BaseUrl);
        var (verifier, code) = await client.GetCodeAsync(clientId, "api offline_access");
        var (_, tokens) = await client.ExchangeCodeAsync(clientId, code, verifier);
        return tokens.GetProperty("refresh_token").GetString()!;
    }

    // ---- Browser access (CORS)

    private static OidcProvider AsBrowserApp(OidcProvider provider, string redirectUri)
    {
        provider.SendAsBrowserApp = true;
        provider.RedirectUri = redirectUri;
        return provider;
    }

    private static BrowserAccessResult BrowserAccessOf(List<FlowStep> steps) =>
        steps.Single(x => x.BrowserAccess is not null).BrowserAccess!;

    [Fact(Timeout = 30000)]
    public async Task A_single_page_app_at_an_allowed_origin_can_read_every_answer()
    {
        var (provider, discovery) = await ProviderAsync("ac-spa", "openid api offline_access");
        AsBrowserApp(provider, "http://localhost:7890/callback");

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        var access = BrowserAccessOf(steps);
        Assert.Equal("http://localhost:7890", access.Origin);
        Assert.True(access.Allowed, string.Join("; ", access.Checks.Select(c => $"{c.Name}: {c.Detail}")));
        Assert.Equal(["Discovery document", "Token endpoint", "UserInfo endpoint: preflight", "UserInfo endpoint"], access.Checks.Select(c => c.Name));
        // The step that shows the request is the one that shows the Origin header, and the answer card carries the verdict.
        Assert.Equal("http://localhost:7890", steps.Single(x => x.Request?.Url.EndsWith("/connect/token") == true).Request!.Headers["Origin"]);
        Assert.Equal("Identity provider validates and issues tokens", steps.Single(x => x.BrowserAccess is not null).Title);
    }

    [Fact(Timeout = 30000)]
    public async Task An_origin_the_server_does_not_know_signs_in_but_is_blocked_from_every_answer()
    {
        var (provider, discovery) = await ProviderAsync("ac-spa-no-cors", "openid api offline_access");
        AsBrowserApp(provider, "http://localhost:7891/callback");

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));   // the server handled the requests
        var access = BrowserAccessOf(steps);
        Assert.False(access.Allowed);
        // The preflight comes first for UserInfo, fails, and a browser would not go on to send the request itself.
        Assert.Equal(["Discovery document", "Token endpoint", "UserInfo endpoint: preflight"], access.Checks.Select(c => c.Name));
        Assert.All(access.Checks, c => Assert.False(c.Passed));
        Assert.Contains(access.Checks, c => c.Detail.Contains("no Access-Control-Allow-Origin"));
    }

    [Fact(Timeout = 30000)]
    public async Task Without_the_option_nothing_is_sent_with_an_Origin_and_nothing_is_reported()
    {
        var (provider, discovery) = await ProviderAsync("ac-spa", "openid api offline_access");

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, ""));

        Assert.All(steps, x => Assert.Null(x.BrowserAccess));
        Assert.DoesNotContain("Origin", steps.Single(x => x.Request?.Url.EndsWith("/connect/token") == true).Request!.Headers.Keys);
    }

    [Fact(Timeout = 30000)]
    public async Task A_redirect_URI_that_is_not_a_web_address_is_not_checked_and_says_why()
    {
        var (provider, discovery) = await ProviderAsync("ac-spa", "openid api offline_access");
        AsBrowserApp(provider, "http://localhost:7890/callback");
        var refreshToken = await GetRefreshTokenAsync("ac-spa");
        provider.RedirectUri = "com.example.app:/callback";

        var steps = await RunAsync(Simulator().SimulateRefreshTokenAsync(provider, discovery, refreshToken, ""));

        var access = BrowserAccessOf(steps);
        Assert.Contains("not a web address", access.NotChecked);
        Assert.Empty(access.Checks);
        Assert.DoesNotContain("Origin", steps[0].Request!.Headers.Keys);
    }

    [Fact(Timeout = 30000)]
    public async Task A_refresh_is_checked_the_same_way()
    {
        var refreshToken = await GetRefreshTokenAsync("ac-spa");
        var (provider, discovery) = await ProviderAsync("ac-spa", "api offline_access");
        AsBrowserApp(provider, "http://localhost:7890/callback");

        var steps = await RunAsync(Simulator().SimulateRefreshTokenAsync(provider, discovery, refreshToken, ""));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        var access = BrowserAccessOf(steps);
        Assert.True(access.Allowed, string.Join("; ", access.Checks.Select(c => $"{c.Name}: {c.Detail}")));
        Assert.Contains(access.Checks, c => c.Name == "Token endpoint");
    }

    [Fact(Timeout = 30000)]
    public async Task A_secret_in_an_Authorization_header_makes_the_browser_ask_first()
    {
        // A browser app has no secret, but a provider set up with one shows what the header costs: a preflight.
        var (provider, discovery) = await ProviderAsync("ac-confidential", "api");
        AsBrowserApp(provider, "http://localhost:7890/callback");
        provider.SecretInHeader = true;

        var steps = await RunAsync(Simulator().SimulateAuthorizationCodePkceAsync(provider, discovery, "confidential-secret"));

        var access = BrowserAccessOf(steps);
        var preflight = access.Checks.Single(c => c.Name == "Token endpoint: preflight");
        Assert.True(preflight.Passed, preflight.Detail);
        Assert.Contains("authorization", preflight.Detail);
    }

    // ---- Device Code

    [Fact(Timeout = 40000)]
    public async Task Device_code_waits_for_the_approval_then_gets_tokens()
    {
        var (provider, discovery) = await ProviderAsync("dc-happy-path", "api");
        var browser = Browser();

        var steps = await RunAsync(Simulator(browser).SimulateDeviceCodeAsync(provider, discovery, ""), browser);

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        Assert.Contains("access_token", steps[^1].Response!.Body);
    }

    [Fact(Timeout = 40000)]
    public async Task Denying_on_the_verification_page_ends_the_device_flow_with_access_denied()
    {
        var (provider, discovery) = await ProviderAsync("dc-denied", "api");
        var browser = Browser(b => b.Decline = true);

        var steps = await RunAsync(Simulator(browser).SimulateDeviceCodeAsync(provider, discovery, ""), browser);

        Assert.Equal("access_denied", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
    }

    // ---- Implicit and Password: the deprecated flows run, and say they are deprecated

    [Fact(Timeout = 30000)]
    public async Task The_implicit_flow_runs_and_carries_a_deprecation_warning()
    {
        var (provider, discovery) = await ProviderAsync("implicit-happy-path", "api");

        var steps = await RunAsync(Simulator().SimulateImplicitAsync(provider, discovery));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        Assert.Contains(steps, x => !string.IsNullOrEmpty(x.DeprecationWarning));
        Assert.Contains("response_type=token", steps[0].Request!.Url);
    }

    [Fact(Timeout = 30000)]
    public async Task The_implicit_flow_refuses_a_redirect_that_names_another_provider_as_its_issuer()
    {
        var (provider, discovery) = await ProviderAsync("implicit-happy-path", "api");

        var steps = await RunAsync(Simulator(Browser(b => b.TamperIssuer = true)).SimulateImplicitAsync(provider, discovery));

        Assert.Equal("issuer_mismatch", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
    }

    [Fact(Timeout = 30000)]
    public async Task The_password_flow_runs_and_carries_a_deprecation_warning()
    {
        var (provider, discovery) = await ProviderAsync("ropc-happy-path", "api");

        var steps = await RunAsync(Simulator().SimulateResourceOwnerPasswordAsync(provider, discovery, "test-user", "test-password", "ropc-happy-path-secret"));

        Assert.All(steps, x => Assert.Equal(FlowStepStatus.Success, x.Status));
        Assert.Contains(steps, x => !string.IsNullOrEmpty(x.DeprecationWarning));
    }

    [Fact(Timeout = 30000)]
    public async Task A_wrong_password_is_reported_as_invalid_grant()
    {
        var (provider, discovery) = await ProviderAsync("ropc-happy-path", "api");

        var steps = await RunAsync(Simulator().SimulateResourceOwnerPasswordAsync(provider, discovery, "test-user", "wrong", "ropc-happy-path-secret"));

        Assert.Equal("invalid_grant", First(steps, FlowStepStatus.Failed).Error!.ErrorCode);
    }
}
