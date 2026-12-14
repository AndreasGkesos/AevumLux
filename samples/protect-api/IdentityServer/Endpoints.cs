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
        app.MapMethods("/connect/authorize", ["GET", "POST"], async (HttpContext http, IOpenIddictScopeManager scopes) =>
        {
            var request = http.GetOpenIddictServerRequest()!;

            var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (Users.FindById(session.Principal?.FindFirstValue(Claims.Subject)) is not { } user)
            {
                var parameters = http.Request.HasFormContentType ? http.Request.Form.ToList() : http.Request.Query.ToList();
                return Results.Challenge(
                    new AuthenticationProperties { RedirectUri = http.Request.Path + QueryString.Create(parameters) },
                    [CookieAuthenticationDefaults.AuthenticationScheme]);
            }

            // What the access token will say about the person: who they are, and their role.
            var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
            identity.SetClaim(Claims.Subject, user.Id);
            if (request.HasScope(Scopes.Profile))
                identity.SetClaim(Claims.Name, user.Name);
            if (user.Role is not null)
                identity.SetClaim(Claims.Role, user.Role);
            identity.SetScopes(request.GetScopes());
            identity.SetResources(await scopes.ListResourcesAsync(identity.GetScopes()).ToListAsync());
            identity.SetDestinations(_ => [Destinations.AccessToken]);

            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapPost("/connect/token", async (HttpContext http, IOpenIddictScopeManager scopes) =>
        {
            var request = http.GetOpenIddictServerRequest()!;

            if (request.IsClientCredentialsGrantType())
            {
                // No person: the program is the subject, and it has no role.
                var service = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
                service.SetClaim(Claims.Subject, request.ClientId);
                service.SetScopes(request.GetScopes());
                service.SetResources(await scopes.ListResourcesAsync(service.GetScopes()).ToListAsync());
                service.SetDestinations(_ => [Destinations.AccessToken]);
                return Results.SignIn(new ClaimsPrincipal(service), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            // Authorization code: OpenIddict has already checked the code and code_verifier.
            var principal = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal!;
            return Users.FindById(principal.GetClaim(Claims.Subject)) is null
                ? Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme])
                : Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapGet("/login", (HttpContext http, IAntiforgery antiforgery, string? returnUrl) =>
            LoginPage.Show(antiforgery.GetAndStoreTokens(http), returnUrl ?? "/"));

        app.MapPost("/login", async (HttpContext http, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))
                return Results.BadRequest();

            var form = await http.Request.ReadFormAsync();
            var returnUrl = form["returnUrl"].ToString();

            if (Users.Find(form["username"].ToString(), form["password"].ToString()) is not { } user)
                return LoginPage.Show(antiforgery.GetAndStoreTokens(http), returnUrl, failed: true);

            var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
            identity.AddClaim(new Claim(Claims.Subject, user.Id));
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            return Results.LocalRedirect(IsLocalPath(returnUrl) ? returnUrl : "/");
        });

        static bool IsLocalPath(string url) =>
            url.Length > 0 && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
    }


}
