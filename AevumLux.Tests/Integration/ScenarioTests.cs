using System.Net;
using System.Text.RegularExpressions;
using AevumLux.Core.Services.Implementations;
using Microsoft.Extensions.Logging.Abstractions;

namespace AevumLux.Tests.Integration;

/// <summary>
/// Each scenario of the bundled test identity server does what SCENARIOS.md says, over real HTTP.
/// These are the cases Flow Simulator is built to show, so a change that breaks one is a regression.
/// </summary>
[Collection(TestIdpCollection.Name)]
public class ScenarioTests(TestIdp idp)
{
    private IdpClient NewClient() => new(idp.BaseUrl);

    // ---- Client Credentials

    [Fact]
    public async Task Client_credentials_happy_path_returns_an_access_token_for_the_api()
    {
        var (status, body) = await NewClient().ClientCredentialsAsync("cc-happy-path", "happy-path-secret", "api");

        Assert.Equal(HttpStatusCode.OK, status);
        var claims = IdpClient.Claims(body.GetProperty("access_token").GetString()!);
        Assert.Equal(900, claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64());
        Assert.Equal("api", IdpClient.Claims(body.GetProperty("access_token").GetString()!).GetProperty("scope").GetString());
    }

    [Fact]
    public async Task Client_credentials_with_the_wrong_secret_is_invalid_client()
    {
        var (status, body) = await NewClient().ClientCredentialsAsync("cc-wrong-secret", "wrong-secret-on-purpose", "api");

        Assert.Equal("invalid_client", IdpClient.Error(body));
        Assert.True(status is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Client_credentials_expired_tokens_live_one_second()
    {
        var (status, body) = await NewClient().ClientCredentialsAsync("cc-expired-tokens", "expired-tokens-secret", "api");

        var claims = IdpClient.Claims(body.GetProperty("access_token").GetString()!);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64());
    }

    [Theory]
    [InlineData("openid")]            // there is no user to identify
    [InlineData("api offline_access")] // nothing to refresh without a user
    public async Task A_client_cannot_ask_for_scopes_it_was_not_given(string scope)
    {
        var (status, body) = await NewClient().ClientCredentialsAsync("cc-happy-path", "happy-path-secret", scope);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(IdpClient.Error(body), new[] { "invalid_scope", "invalid_request" });
    }

    [Fact]
    public async Task A_token_from_the_server_passes_the_apps_own_validator_using_the_servers_keys()
    {
        var (_, body) = await NewClient().ClientCredentialsAsync("cc-happy-path", "happy-path-secret", "api");
        var service = new TokenValidationService(new HttpClient(), NullLogger<TokenValidationService>.Instance);

        var result = await service.ValidateAsync(
            body.GetProperty("access_token").GetString()!, idp.BaseUrl + "/.well-known/jwks", idp.BaseUrl + "/", "api");

        Assert.DoesNotContain(result.Checks, c => c.Failed);
    }

    // ---- Authorization Code + PKCE

    [Fact]
    public async Task Authorization_code_happy_path_gives_access_ID_and_refresh_tokens()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-happy-path", "openid api offline_access");

        var (status, body) = await client.ExchangeCodeAsync("ac-happy-path", code, verifier);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.TryGetProperty("access_token", out _));
        Assert.True(body.TryGetProperty("id_token", out _));
        Assert.True(body.TryGetProperty("refresh_token", out _));
    }

    [Fact]
    public async Task The_state_comes_back_on_the_redirect()
    {
        var (_, challenge) = IdpClient.NewPkce();

        var (status, location) = await NewClient().AuthorizeAsync("ac-happy-path", "api", challenge);

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Equal("state-1", IdpClient.QueryValue(location, "state"));
    }

    [Fact]
    public async Task A_wrong_code_verifier_is_refused()
    {
        var client = NewClient();
        var (_, code) = await client.GetCodeAsync("ac-happy-path", "api");

        var (_, body) = await client.ExchangeCodeAsync("ac-happy-path", code, "not-the-verifier-that-made-the-challenge");

        Assert.Equal("invalid_grant", IdpClient.Error(body));
    }

    [Fact]
    public async Task A_code_can_be_used_only_once()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-happy-path", "api");
        await client.ExchangeCodeAsync("ac-happy-path", code, verifier);

        var (_, second) = await client.ExchangeCodeAsync("ac-happy-path", code, verifier);

        Assert.Equal("invalid_grant", IdpClient.Error(second));
    }

    [Fact]
    public async Task A_confidential_client_must_send_its_secret()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-confidential", "api");

        var (_, withoutSecret) = await client.ExchangeCodeAsync("ac-confidential", code, verifier);

        Assert.Equal("invalid_client", IdpClient.Error(withoutSecret));
    }

    [Fact]
    public async Task A_confidential_client_with_its_secret_gets_tokens()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-confidential", "api");

        var (status, _) = await client.ExchangeCodeAsync("ac-confidential", code, verifier, "confidential-secret");

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task A_narrow_scope_scenario_grants_less_than_was_asked_and_no_refresh_token()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-narrow-scope", "api offline_access");

        var (_, body) = await client.ExchangeCodeAsync("ac-narrow-scope", code, verifier);

        Assert.Equal("api", IdpClient.Claims(body.GetProperty("access_token").GetString()!).GetProperty("scope").GetString());
        Assert.False(body.TryGetProperty("refresh_token", out _));
    }

    [Fact]
    public async Task The_scp_and_roles_scenario_puts_scp_and_roles_in_the_access_token()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-scp-roles", "api");

        var (_, body) = await client.ExchangeCodeAsync("ac-scp-roles", code, verifier);
        var claims = IdpClient.Claims(body.GetProperty("access_token").GetString()!);

        Assert.Equal("api", claims.GetProperty("scp").GetString());
        Assert.Contains("Orders.Read", claims.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task The_wrong_audience_scenario_adds_another_app_to_the_ID_token()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-wrong-audience", "openid api");

        var (_, body) = await client.ExchangeCodeAsync("ac-wrong-audience", code, verifier);
        var aud = IdpClient.Claims(body.GetProperty("id_token").GetString()!).GetProperty("aud");

        Assert.Contains("some-other-app", aud.EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task The_expired_code_scenario_gives_a_code_that_no_longer_works()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-expired-code", "api");

        var (_, body) = await client.ExchangeCodeAsync("ac-expired-code", code, verifier);

        Assert.Equal("invalid_grant", IdpClient.Error(body));
    }

    [Fact]
    public async Task Declining_on_the_login_page_returns_access_denied_to_the_app()
    {
        var (_, challenge) = IdpClient.NewPkce();

        var (status, location) = await NewClient().AuthorizeAsync("ac-user-declines", "openid api", challenge, decline: true);

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Equal("access_denied", IdpClient.QueryValue(location, "error"));
        Assert.Equal("state-1", IdpClient.QueryValue(location, "state"));
    }

    [Theory]
    [InlineData("openid api", false, false)]
    [InlineData("openid profile api", true, false)]
    [InlineData("openid email api", false, true)]
    public async Task The_name_and_email_are_in_the_tokens_only_when_their_scope_was_asked_for(string scope, bool hasName, bool hasEmail)
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-happy-path", scope);

        var (_, body) = await client.ExchangeCodeAsync("ac-happy-path", code, verifier);

        foreach (var token in new[] { "id_token", "access_token" })
        {
            var claims = IdpClient.Claims(body.GetProperty(token).GetString()!);
            Assert.Equal(hasName, claims.TryGetProperty("name", out _));
            Assert.Equal(hasEmail, claims.TryGetProperty("email", out _));
        }
    }

    [Theory]
    [InlineData(null)]      // no PKCE at all
    [InlineData("plain")]   // the verifier itself travels in the address
    public async Task The_code_flow_needs_a_PKCE_challenge_and_refuses_the_plain_method(string? method)
    {
        var (_, challenge) = IdpClient.NewPkce();

        var (status, location) = await NewClient().AuthorizeAsync("ac-happy-path", "api", challenge, challengeMethod: method);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Null(IdpClient.QueryValue(location, "code"));
    }

    [Fact]
    public async Task An_unregistered_redirect_URI_is_never_redirected_to()
    {
        var (_, challenge) = IdpClient.NewPkce();

        // ac-wrong-redirect has only :9999 registered, and this request asks for :7890.
        var (status, location) = await NewClient().AuthorizeAsync("ac-wrong-redirect", "api", challenge);

        Assert.NotEqual(HttpStatusCode.Redirect, status);
        Assert.Null(location);
    }

    [Fact]
    public async Task A_client_cannot_ask_for_a_scope_it_was_not_given()
    {
        var (_, challenge) = IdpClient.NewPkce();

        // ac-narrow-scope may use "api" and "offline_access", not "profile".
        var (status, location) = await NewClient().AuthorizeAsync("ac-narrow-scope", "api profile", challenge);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Null(IdpClient.QueryValue(location, "code"));
    }

    [Fact]
    public async Task The_error_page_scenario_shows_an_error_page_for_an_unregistered_redirect_URI()
    {
        var query = "client_id=ac-error-page&response_type=code&scope=api&state=s&code_challenge_method=S256" +
                    $"&code_challenge={IdpClient.NewPkce().Challenge}&redirect_uri={Uri.EscapeDataString(IdpClient.RedirectUri)}";
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        var response = await http.GetAsync($"{idp.BaseUrl}/connect/authorize?{query}");
        var page = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("redirect_uri", page);
    }

    // ---- Implicit (deprecated)

    [Fact]
    public async Task The_implicit_flow_returns_the_access_token_in_the_URL_fragment()
    {
        var (_, challenge) = IdpClient.NewPkce();

        var (status, location) = await NewClient().AuthorizeAsync("implicit-happy-path", "api", challenge, responseType: "token");

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.False(string.IsNullOrEmpty(IdpClient.QueryValue(location, "access_token", fragment: true)));
        Assert.Equal("state-1", IdpClient.QueryValue(location, "state", fragment: true));
    }

    // ---- Refresh Token

    [Fact]
    public async Task A_refresh_token_gives_new_tokens()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("ac-happy-path", "api offline_access");
        var (_, first) = await client.ExchangeCodeAsync("ac-happy-path", code, verifier);

        var (status, second) = await client.PostFormAsync("/connect/token",
            ("grant_type", "refresh_token"), ("client_id", "ac-happy-path"), ("refresh_token", first.GetProperty("refresh_token").GetString()!));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEqual(first.GetProperty("access_token").GetString(), second.GetProperty("access_token").GetString());
    }

    [Fact]
    public async Task The_expired_refresh_token_scenario_is_refused()
    {
        var client = NewClient();
        var (verifier, code) = await client.GetCodeAsync("rt-expired", "api offline_access");
        var (_, first) = await client.ExchangeCodeAsync("rt-expired", code, verifier);

        var (_, body) = await client.PostFormAsync("/connect/token",
            ("grant_type", "refresh_token"), ("client_id", "rt-expired"), ("refresh_token", first.GetProperty("refresh_token").GetString()!));

        Assert.Equal("invalid_grant", IdpClient.Error(body));
    }

    // ---- Password (deprecated)

    [Fact]
    public async Task The_password_grant_still_works_for_its_scenario()
    {
        var (status, body) = await NewClient().PostFormAsync("/connect/token",
            ("grant_type", "password"), ("client_id", "ropc-happy-path"), ("client_secret", "ropc-happy-path-secret"),
            ("username", "test-user"), ("password", "test-password"), ("scope", "api"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task The_password_grant_refuses_a_wrong_password()
    {
        var (status, body) = await NewClient().PostFormAsync("/connect/token",
            ("grant_type", "password"), ("client_id", "ropc-happy-path"), ("client_secret", "ropc-happy-path-secret"),
            ("username", "test-user"), ("password", "wrong"), ("scope", "api"));

        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal("invalid_grant", IdpClient.Error(body));
    }
}

/// <summary>The device flow: a code is shown, someone signs in and approves on another device, the first one polls.</summary>
[Collection(TestIdpCollection.Name)]
public class DeviceFlowTests(TestIdp idp)
{
    private const string GrantType = "urn:ietf:params:oauth:grant-type:device_code";

    private readonly IdpClient _device = new(idp.BaseUrl);

    private async Task<(string DeviceCode, string UserCode)> StartAsync(string clientId)
    {
        var (status, body) = await _device.PostFormAsync("/connect/device", ("client_id", clientId), ("scope", "api"));
        Assert.Equal(HttpStatusCode.OK, status);
        return (body.GetProperty("device_code").GetString()!, body.GetProperty("user_code").GetString()!);
    }

    private Task<(HttpStatusCode Status, System.Text.Json.JsonElement Body)> PollAsync(string clientId, string deviceCode) =>
        _device.PostFormAsync("/connect/token", ("grant_type", GrantType), ("client_id", clientId), ("device_code", deviceCode));

    /// <summary>Signs in on the verification page, then presses Allow or Deny, like a person on their phone.</summary>
    private async Task DecideAsync(string userCode, string decision, bool sendToken = true)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() };
        using var phone = new HttpClient(handler);

        var login = await phone.PostAsync($"{idp.BaseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "test-user", ["password"] = "test-password", ["user_code"] = userCode,
        }));
        var page = await (await phone.GetAsync(new Uri(new Uri(idp.BaseUrl), login.Headers.Location!))).Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);

        await phone.PostAsync($"{idp.BaseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_code"] = userCode, ["decision"] = decision, ["__RequestVerificationToken"] = sendToken ? token : "",
        }));
    }

    [Fact]
    public async Task The_device_waits_until_the_person_approves_then_gets_tokens()
    {
        var (deviceCode, userCode) = await StartAsync("dc-happy-path");

        var (_, pending) = await PollAsync("dc-happy-path", deviceCode);
        await DecideAsync(userCode, "allow");
        var (status, approved) = await PollAsync("dc-happy-path", deviceCode);

        Assert.Equal("authorization_pending", IdpClient.Error(pending));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(approved.TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task Denying_makes_the_device_get_access_denied()
    {
        var (deviceCode, userCode) = await StartAsync("dc-denied");

        await DecideAsync(userCode, "deny");
        var (_, body) = await PollAsync("dc-denied", deviceCode);

        Assert.Equal("access_denied", IdpClient.Error(body));
    }

    [Fact]
    public async Task A_wrong_password_on_the_verification_page_signs_nobody_in()
    {
        var (deviceCode, userCode) = await StartAsync("dc-happy-path");
        using var phone = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() });

        var response = await phone.PostAsync($"{idp.BaseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "test-user", ["password"] = "not-the-password", ["user_code"] = userCode,
        }));
        var (_, body) = await PollAsync("dc-happy-path", deviceCode);

        Assert.Contains("Incorrect username, password, or code", await response.Content.ReadAsStringAsync());
        Assert.Equal("authorization_pending", IdpClient.Error(body));
    }

    [Fact]
    public async Task Approving_without_the_anti_forgery_token_does_nothing()
    {
        var (deviceCode, userCode) = await StartAsync("dc-happy-path");

        // Signed in, but a POST from another site cannot know the token that is on the page.
        await DecideAsync(userCode, "allow", sendToken: false);
        var (_, body) = await PollAsync("dc-happy-path", deviceCode);

        Assert.Equal("authorization_pending", IdpClient.Error(body));
    }
}
