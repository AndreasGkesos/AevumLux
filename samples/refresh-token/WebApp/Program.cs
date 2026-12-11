// The web app from Authorization Code + PKCE, now renewing its access token with the refresh token.
// Run: dotnet run, then open http://localhost:7890
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:7890");
builder.Services.AddHttpClient();
builder.Services.AddAuthorization();

builder.Services
    .AddAuthentication(options =>
    {
        // Your own session is a cookie. The provider is only asked when there is none.
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.Name = "MyAuth.WebApp";   // not the server's cookie name
        // Runs on every request that carries the session cookie.
        options.Events.OnValidatePrincipal = RefreshIfNeededAsync;
    })
    .AddOpenIdConnect(options =>
    {
        options.Authority = "http://localhost:5200";   // your provider's issuer URL
        options.ClientId = "my-web";
        // Keep a real secret out of source control: dotnet user-secrets init, then dotnet user-secrets set Oidc:ClientSecret <value>
        options.ClientSecret = builder.Configuration["Oidc:ClientSecret"] ?? "my-web-secret";
        options.CallbackPath = "/callback";            // must match the registered redirect URI

        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;

        options.Scope.Clear();
        options.Scope.Add("openid");          // who signed in
        options.Scope.Add("profile");         // their name
        options.Scope.Add("offline_access");  // a refresh token
        options.Scope.Add("api");             // your API

        options.SaveTokens = true;            // keep the tokens in the session
        options.MapInboundClaims = false;     // keep claim names as the provider sends them
        options.TokenValidationParameters.NameClaimType = "name";

        // Only for local development on plain HTTP. Leave these out in production.
        options.RequireHttpsMetadata = false;
        options.NonceCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

        // The provider redirected back with an error, or the code could not be exchanged.
        options.Events.OnRemoteFailure = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
            logger.LogWarning(context.Failure, "Sign-in failed");
            // Don't echo the provider's text into your page. Send the user somewhere to try again.
            context.Response.Redirect("/signin-failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// Any protected page starts the login. The handler creates state, nonce and the PKCE
// code_verifier, keeps them in short-lived cookies and redirects to /authorize.
app.MapGet("/", (HttpContext http) => $"Signed in as {http.User.Identity?.Name} ({http.User.FindFirst("sub")?.Value})")
    .RequireAuthorization();

app.MapGet("/signin-failed", () => "Sign-in failed. Open / to try again.");

app.MapGet("/call-api", async (HttpContext http, IHttpClientFactory clients) =>
{
    var accessToken = await http.GetTokenAsync("access_token");

    var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:5100/orders");
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    var response = await clients.CreateClient().SendAsync(request);

    // 401: the token is missing, expired or not meant for this API. 403: it lacks a permission.
    return Results.Text($"API answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}).RequireAuthorization();

app.Run();

// Renews the access token shortly before it expires, and stores the new tokens in the session.
static async Task RefreshIfNeededAsync(CookieValidatePrincipalContext context)
{
    var expiresAt = context.Properties.GetTokenValue("expires_at");
    var refreshToken = context.Properties.GetTokenValue("refresh_token");
    if (expiresAt is null || refreshToken is null) return;

    // Renew a minute early, so a request never travels with a token about to expire.
    if (DateTimeOffset.Parse(expiresAt, CultureInfo.InvariantCulture) - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1))
        return;

    // The token endpoint and client settings, from the sign-in handler's configuration.
    var oidc = context.HttpContext.RequestServices
        .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
        .Get(OpenIdConnectDefaults.AuthenticationScheme);
    var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
    OpenIdConnectConfiguration configuration;
    try
    {
        configuration = await oidc.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted);
    }
    catch (InvalidOperationException ex)
    {
        logger.LogWarning("Refresh could not read the identity server's settings: {Message}", ex.Message);
        return;
    }

    var form = new Dictionary<string, string>
    {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = refreshToken,
        ["client_id"] = oidc.ClientId!,
    };
    if (oidc.ClientSecret is not null) form["client_secret"] = oidc.ClientSecret;

    HttpResponseMessage response;
    try
    {
        response = await oidc.Backchannel.PostAsync(configuration.TokenEndpoint, new FormUrlEncodedContent(form));
    }
    catch (HttpRequestException ex)
    {
        // The identity server is unreachable. That says nothing about the refresh token, so keep
        // the session and try again on the next request instead of failing every page.
        logger.LogWarning("Refresh could not reach the identity server: {Message}", ex.Message);
        return;
    }

    // 5xx: the server is having trouble. Same as unreachable: keep the session.
    if ((int)response.StatusCode >= 500)
    {
        logger.LogWarning("Refresh got {Status} from the identity server", (int)response.StatusCode);
        return;
    }

    if (!response.IsSuccessStatusCode)
    {
        // invalid_grant: expired, revoked or already used. The user has to sign in again.
        logger.LogWarning("Refresh failed: {Body}", await response.Content.ReadAsStringAsync());
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return;
    }

    var tokens = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    var lifetime = tokens.GetProperty("expires_in").GetInt32();

    context.Properties.UpdateTokenValue("access_token", tokens.GetProperty("access_token").GetString()!);
    // Providers that rotate send a new refresh token, and the old one stops working: store it.
    if (tokens.TryGetProperty("refresh_token", out var newRefreshToken))
        context.Properties.UpdateTokenValue("refresh_token", newRefreshToken.GetString()!);
    context.Properties.UpdateTokenValue("expires_at",
        DateTimeOffset.UtcNow.AddSeconds(lifetime).ToString("o", CultureInfo.InvariantCulture));

    context.ShouldRenew = true;   // write the cookie again
    logger.LogInformation("Access token renewed");
}
