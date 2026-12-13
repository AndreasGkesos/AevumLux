using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>
/// What you would set up in an admin screen. Three kinds of thing are registered, and the names below
/// are the ones the rest of this guide uses:
///
///   API      "api"        the API your service calls. Its name becomes "aud" in the access tokens made for it.
///   Scope    "api"        a permission on that API. A token that carries it may call "api".
///   Client   "my-worker"  a program that asks for tokens. It may ask only for the scopes registered on it.
///
/// One server can protect several APIs. Each is registered the same way, with its own name and scope, and
/// each program is given only the scopes it needs. Below, "api2" stands for a second API, and a second
/// program, "my-reporter", is the only one that may use it. "my-worker" asking for "api2" is refused.
/// </summary>
public static class Seed
{
    public static async Task SeedAsync(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var scopes = scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        // A scope is a permission. Resources says which API it is a permission on, and that name is
        // what the access token gets as "aud". Both are called "api" here to keep it short.
        await scopes.CreateAsync(new OpenIddictScopeDescriptor { Name = "api", Resources = { "api" } });

        // A second API with its own scope.
        await scopes.CreateAsync(new OpenIddictScopeDescriptor { Name = "api2", Resources = { "api2" } });

        // What a program may do. Anything not listed is refused, scopes included.
        static OpenIddictApplicationDescriptor Service(string id, string scope) => new()
        {
            ClientId = id,
            // OpenIddict stores only a hash of this. In real life, generate a long random one.
            ClientSecret = id + "-secret",
            ClientType = ClientTypes.Confidential,
            Permissions =
            {
                Permissions.Endpoints.Token,
                Permissions.GrantTypes.ClientCredentials,
                Permissions.Prefixes.Scope + scope,
            },
        };

        await applications.CreateAsync(Service("my-worker", "api"));      // may use the first API only
        await applications.CreateAsync(Service("my-reporter", "api2"));   // may use the second API only
    }
}
