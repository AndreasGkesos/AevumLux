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
        // The page the person opens on their phone or computer. They sign in, type the code and approve.
        app.MapMethods("/connect/verify", ["GET", "POST"], async (HttpContext http, IAntiforgery antiforgery, IOpenIddictScopeManager scopes) =>
        {
            // Not signed in yet: show the login page, then come back here.
            var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (Users.FindById(session.Principal?.FindFirstValue(Claims.Subject)) is not { } user)
            {
                return Results.Challenge(
                    new AuthenticationProperties { RedirectUri = "/connect/verify" + http.Request.QueryString },
                    [CookieAuthenticationDefaults.AuthenticationScheme]);
            }

            // No code yet: ask for it.
            if (string.IsNullOrEmpty(http.GetOpenIddictServerRequest()?.UserCode))
                return VerifyPage.AskCode(antiforgery.GetAndStoreTokens(http));

            // OpenIddict looks the code up. For a wrong or expired one there is no client_id.
            var pending = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            var clientId = pending.Principal?.GetClaim(Claims.ClientId);
            if (string.IsNullOrEmpty(clientId))
                return VerifyPage.AskCode(antiforgery.GetAndStoreTokens(http), failed: true);

            var userCode = http.GetOpenIddictServerRequest()!.UserCode!;
            var decision = http.Request.HasFormContentType ? http.Request.Form["decision"].ToString() : "";

            // Never approve just because a link was opened: ask the person, naming who wants access.
            if (decision.Length == 0)
                return VerifyPage.Confirm(antiforgery.GetAndStoreTokens(http), userCode, clientId, pending.Principal!.GetScopes());

            if (!await antiforgery.IsRequestValidAsync(http))
                return Results.BadRequest();

            if (decision != "approve")
            {
                // The device's next poll gets access_denied.
                return Results.Forbid(
                    new AuthenticationProperties { RedirectUri = "/connect/done" },
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            // What the tokens will say about the user.
            var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
            identity.SetClaim(Claims.Subject, user.Id);
            identity.SetClaim(Claims.Name, user.Name);
            identity.SetScopes(pending.Principal!.GetScopes());   // what the device asked for

            var resources = new List<string>();
            await foreach (var resource in scopes.ListResourcesAsync(identity.GetScopes()))
                resources.Add(resource);
            identity.SetResources(resources);

            identity.SetDestinations(claim => claim.Type == Claims.Name && !identity.HasScope(Scopes.Profile)
                ? []
                : [Destinations.AccessToken, Destinations.IdentityToken]);

            return Results.SignIn(new ClaimsPrincipal(identity),
                new AuthenticationProperties { RedirectUri = "/connect/done" },
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapGet("/connect/done", () => "Done. You can close this window and go back to your device.");

        // The device polls here. OpenIddict itself answers authorization_pending until the person approves.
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
