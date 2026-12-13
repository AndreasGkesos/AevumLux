using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>
/// What you would set up in an admin screen. Three kinds of thing are registered, and the names below
/// are the ones the rest of this guide uses:
///
///   API      "api"     the API you build in step 3. Its name becomes "aud" in the access tokens made for it.
///   Scope    "api"     a permission on that API. A token that carries it may call "api".
///   Client   "my-app"  an app that asks for tokens. It may ask only for the scopes registered on it.
///
/// One server can protect several APIs. Each is registered the same way, with its own name and scope,
/// and each client is given only the scopes it needs. Below, "api2" stands for a second API: only "my-web"
/// may ask for it. A token made for it carries aud "api2", so the API of step 3, which wants aud "api",
/// refuses it. That is how one API's tokens can't be used on another.
/// </summary>
public static class Seed
{
    public static async Task SeedAsync(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var scopes = scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        // A scope is a permission. Resources says which API it is a permission on, and that name is
        // what the access token gets as "aud". The scope and the API are both called "api" here to keep
        // it short. They could differ: the scope "orders.read" on the API "orders-api".
        await scopes.CreateAsync(new OpenIddictScopeDescriptor { Name = "api", Resources = { "api" } });

        // A second API with its own scope. Nothing else about the server changes.
        await scopes.CreateAsync(new OpenIddictScopeDescriptor { Name = "api2", Resources = { "api2" } });

        // What a client may do. Anything not listed is refused, scopes included.
        static OpenIddictApplicationDescriptor Client(string id, string type, params string[] allowedScopes)
        {
            var client = new OpenIddictApplicationDescriptor
            {
                ClientId = id,
                ClientType = type,
                RedirectUris = { new Uri("http://localhost:7890/callback") },
                Requirements = { Requirements.Features.ProofKeyForCodeExchange },
                Permissions =
                {
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.GrantTypes.RefreshToken,
                    Permissions.ResponseTypes.Code,
                    Permissions.Prefixes.Scope + Scopes.Profile,
                },
            };
            foreach (var allowed in allowedScopes)
                client.Permissions.Add(Permissions.Prefixes.Scope + allowed);
            return client;
        }

        // A single-page app can't keep a secret: anyone can read its code. It may use the first API only.
        await applications.CreateAsync(Client("my-app", ClientTypes.Public, "api"));

        // A web app with a server can keep a secret, and should prove who it is with one. It may use both APIs.
        var web = Client("my-web", ClientTypes.Confidential, "api", "api2");
        web.ClientSecret = "my-web-secret";   // in real life long, random and kept out of source control
        await applications.CreateAsync(web);
    }
}
