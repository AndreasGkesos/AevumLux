using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

public static class TokenRefresh
{
    // Renews the access token shortly before it expires, and stores the new tokens in the session.
    public static async Task RefreshIfNeededAsync(CookieValidatePrincipalContext context)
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
}
