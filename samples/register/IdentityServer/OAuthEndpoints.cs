using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>The OAuth and OpenID Connect addresses: the ones an app's sign-in library talks to.</summary>
public static class OAuthEndpoints
{
    public static void MapOAuthEndpoints(this WebApplication app)
    {
        // OpenIddict has already checked client_id, redirect_uri, scopes and PKCE when this runs.
        app.MapMethods("/connect/authorize", ["GET", "POST"], async (HttpContext http) =>
        {
            var request = http.GetOpenIddictServerRequest()!;

            // Not signed in yet: show the login page, then come back to this same request.
            var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (Users.FindById(session.Principal?.FindFirstValue(Claims.Subject)) is not { } user)
            {
                // screen_hint is not part of the standard, but providers such as Auth0 use it: the app's
                // "Create account" button asks for the sign-up page first. Dropped from the way back, so it
                // doesn't ask again once the person has an account.
                var parameters = (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
                    .Where(parameter => parameter.Key != "screen_hint").ToList();
                var returnUrl = http.Request.Path + QueryString.Create(parameters);

                if ((string?)request.GetParameter("screen_hint") == "signup")
                    return Results.Redirect("/register?returnUrl=" + Uri.EscapeDataString(returnUrl));

                return Results.Challenge(
                    new AuthenticationProperties { RedirectUri = returnUrl },
                    [CookieAuthenticationDefaults.AuthenticationScheme]);
            }

            // What the tokens will say about the user.
            var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
            identity.SetClaim(Claims.Subject, user.Id);
            identity.SetClaim(Claims.Name, user.Name);
            identity.SetClaim(Claims.Email, user.Email);
            identity.AddClaim(new Claim(Claims.EmailVerified, "true", ClaimValueTypes.Boolean));   // a sign-in needs a confirmed email
            identity.SetScopes(request.GetScopes());

            // Which claims go into the ID token: only what the scopes asked for.
            identity.SetDestinations(claim => claim.Type switch
            {
                Claims.Name when identity.HasScope(Scopes.Profile) => [Destinations.IdentityToken],
                Claims.Email or Claims.EmailVerified when identity.HasScope(Scopes.Email) => [Destinations.IdentityToken],
                _ => [],
            });

            // OpenIddict creates the code and redirects back to the app.
            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        // OpenIddict has already checked the code and code_verifier.
        app.MapPost("/connect/token", async (HttpContext http) =>
        {
            var principal = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal!;

            // The user may have been removed since signing in.
            if (Users.FindById(principal.GetClaim(Claims.Subject)) is null)
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

            return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        // Sign-out. OpenIddict has already checked id_token_hint and that post_logout_redirect_uri is registered.
        // Two sessions end here: this server's own cookie, and (through OpenIddict) the request itself.
        // The app ends its own session before it sends the browser here.
        // A full server also asks "Do you want to sign out?" when the request has no id_token_hint,
        // so another site can't sign people out by embedding this address.
        app.MapMethods("/connect/logout", ["GET", "POST"], async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

            // OpenIddict redirects to post_logout_redirect_uri, or to "/" when the app sent none.
            return Results.SignOut(
                new AuthenticationProperties { RedirectUri = "/" },
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        });

        app.MapGet("/", Pages.Home);
    }
}
