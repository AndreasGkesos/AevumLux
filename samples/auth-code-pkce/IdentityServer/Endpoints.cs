using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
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
        // OpenIddict has already checked client_id, redirect_uri, scopes and PKCE when this runs.
        app.MapMethods("/connect/authorize", ["GET", "POST"], async (HttpContext http, IOpenIddictScopeManager scopes) =>
        {
            var request = http.GetOpenIddictServerRequest()!;
            // A full server also honours prompt=login and prompt=none; this short one ignores them.

            // Not signed in yet: show the login page, then come back to this same request.
            var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (Users.FindById(session.Principal?.FindFirstValue(Claims.Subject)) is not { } user)
            {
                var parameters = http.Request.HasFormContentType ? http.Request.Form.ToList() : http.Request.Query.ToList();
                return Results.Challenge(
                    new AuthenticationProperties { RedirectUri = http.Request.Path + QueryString.Create(parameters) },
                    [CookieAuthenticationDefaults.AuthenticationScheme]);
            }

            // What the tokens will say about the user.
            var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
            identity.SetClaim(Claims.Subject, user.Id);
            identity.SetClaim(Claims.Name, user.Name);
            identity.SetScopes(request.GetScopes());

            var resources = new List<string>();
            await foreach (var resource in scopes.ListResourcesAsync(identity.GetScopes()))
                resources.Add(resource);
            identity.SetResources(resources);

            // Which claims go into which token. The name goes out only if "profile" was asked for.
            identity.SetDestinations(claim => claim.Type == Claims.Name && !identity.HasScope(Scopes.Profile)
                ? []
                : [Destinations.AccessToken, Destinations.IdentityToken]);

            // OpenIddict creates the code and redirects back to the app.
            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        // OpenIddict has already checked the code and code_verifier, or the refresh token.
        app.MapPost("/connect/token", async (HttpContext http) =>
        {
            var principal = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal!;

            // The user may have been removed since signing in.
            if (Users.FindById(principal.GetClaim(Claims.Subject)) is null)
            {
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapGet("/login", (HttpContext http, IAntiforgery antiforgery, string? returnUrl) =>
            LoginPage.Show(antiforgery.GetAndStoreTokens(http), returnUrl ?? "/"));

        app.MapPost("/login", async (HttpContext http, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))   // stops another site from submitting this form
                return Results.BadRequest();

            var form = await http.Request.ReadFormAsync();
            var returnUrl = form["returnUrl"].ToString();

            if (Users.Find(form["username"].ToString(), form["password"].ToString()) is not { } user)
                return LoginPage.Show(antiforgery.GetAndStoreTokens(http), returnUrl, failed: true);

            var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
            identity.AddClaim(new Claim(Claims.Subject, user.Id));
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            // Only ever back to a page of this server, never to an address someone slipped into the link.
            return Results.LocalRedirect(IsLocalPath(returnUrl) ? returnUrl : "/");
        });
    }

    // A local path starts with one slash. Empty, "//host" and full addresses would make LocalRedirect throw.
    static bool IsLocalPath(string url) =>
        url.Length > 0 && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
}
