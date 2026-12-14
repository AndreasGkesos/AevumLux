using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>The addresses this server answers on.</summary>
public static class Endpoints
{
    public static void MapEndpoints(this WebApplication app)
    {
        // OpenIddict has already checked the client_id, the secret and the scopes when this runs.
        app.MapPost("/connect/token", async (HttpContext http, IOpenIddictScopeManager scopes) =>
        {
            var request = http.GetOpenIddictServerRequest()!;

            // OpenIddict lets openid through whatever the client may use, and with no user it means nothing.
            // offline_access is turned away by OpenIddict itself (invalid_request): this server has no refresh flow.
            if (request.HasScope(Scopes.OpenId) || request.HasScope(Scopes.OfflineAccess))
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidScope,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "A service has no user: ask only for its API scopes.",
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

            // There is no user: the token is about the service itself.
            var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            identity.SetClaim(Claims.Subject, request.ClientId);
            identity.SetScopes(request.GetScopes());

            var resources = new List<string>();
            await foreach (var resource in scopes.ListResourcesAsync(identity.GetScopes()))
                resources.Add(resource);
            identity.SetResources(resources);
            identity.SetDestinations(_ => [Destinations.AccessToken]);

            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });
    }
}
