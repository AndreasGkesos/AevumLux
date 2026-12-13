using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>
/// What you would set up in an admin screen. This server protects two APIs, each with its own scopes:
///
///   API "orders-api"    scopes orders.read, orders.write     the API you build in this guide
///   API "billing-api"   scope  billing.read                   another API, which this guide doesn't build
///
/// A scope is a permission on one API, and the API's name becomes "aud" in the access tokens made for it.
/// A client, an app or program that asks for tokens, is registered with the scopes it may ask for:
///
///   my-app         a person signs in         orders.read, orders.write
///   reporting-job  a program                 orders.read
///   my-service     a program                 orders.read, orders.write, billing.read
///
/// A token made for billing-api carries aud "billing-api", so the orders API refuses it even though it is a
/// genuine token from the same server. Try it with the Client project.
/// </summary>
public static class Seed
{
    public static async Task SeedAsync(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var scopes = scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        // Each scope is a permission, with the API it is a permission on.
        foreach (var name in new[] { "orders.read", "orders.write" })
            await scopes.CreateAsync(new OpenIddictScopeDescriptor { Name = name, Resources = { "orders-api" } });
        await scopes.CreateAsync(new OpenIddictScopeDescriptor { Name = "billing.read", Resources = { "billing-api" } });

        // A person signs in through this app. A public client: no secret. It can't reach billing.
        await applications.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = "my-app",
            ClientType = ClientTypes.Public,
            RedirectUris = { new Uri("http://localhost:7890/callback") },
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
            Permissions =
            {
                Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
                Permissions.GrantTypes.AuthorizationCode, Permissions.ResponseTypes.Code,
                Permissions.Prefixes.Scope + Scopes.Profile,
                Permissions.Prefixes.Scope + "orders.read", Permissions.Prefixes.Scope + "orders.write",
            },
        });

        // Programs with no person involved, each with the scopes it needs and no more.
        static OpenIddictApplicationDescriptor Service(string id, params string[] allowedScopes)
        {
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = id,
                ClientSecret = id + "-secret",   // in real life long, random and kept out of source control
                Permissions = { Permissions.Endpoints.Token, Permissions.GrantTypes.ClientCredentials },
            };
            foreach (var allowed in allowedScopes)
                descriptor.Permissions.Add(Permissions.Prefixes.Scope + allowed);
            return descriptor;
        }

        await applications.CreateAsync(Service("reporting-job", "orders.read"));
        await applications.CreateAsync(Service("my-service", "orders.read", "orders.write", "billing.read"));
    }
}
