using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>
/// What you would set up in an admin screen: the two clients. This server protects no API of its own, only
/// sign-in, so there is no API and no scope of your own to register. The scopes "profile" and "email" are
/// the standard ones: they decide which details about the person go into the ID token.
/// </summary>
public static class Seed
{
    public static async Task SeedAsync(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        // Everything both clients may do. Anything not listed is refused.
        static OpenIddictApplicationDescriptor Client(string id, string type, string signedOutUri) => new()
        {
            ClientId = id,
            ClientType = type,
            RedirectUris = { new Uri("http://localhost:7890/callback") },
            // Where the browser may be sent after signing out. Anything else is refused.
            PostLogoutRedirectUris = { new Uri(signedOutUri) },
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
            Permissions =
            {
                Permissions.Endpoints.Authorization,
                Permissions.Endpoints.Token,
                Permissions.Endpoints.EndSession,
                Permissions.GrantTypes.AuthorizationCode,
                Permissions.ResponseTypes.Code,
                Permissions.Prefixes.Scope + Scopes.Profile,
                Permissions.Prefixes.Scope + Scopes.Email,
            },
        };

        // A single-page app can't keep a secret: anyone can read its code.
        await applications.CreateAsync(Client("my-app", ClientTypes.Public, "http://localhost:7890/"));

        // A web app with a server can, and should prove who it is with one.
        var web = Client("my-web", ClientTypes.Confidential, "http://localhost:7890/signout-callback-oidc");
        web.ClientSecret = "my-web-secret";   // in real life long, random and kept out of source control
        await applications.CreateAsync(web);
    }
}
