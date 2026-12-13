using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>
/// What you would set up in an admin screen. Three kinds of thing are registered, and the names below
/// are the ones the rest of this guide uses:
///
///   API      "api"        the API your device calls. Its name becomes "aud" in the access tokens made for it.
///   Scope    "api"        a permission on that API. A token that carries it may call "api".
///   Client   "my-device"  the program on the device. It may ask only for the scopes registered on it.
///
/// A second API would be registered the same way, with its own name and scope ("api2"), and given to
/// only the clients that need it. The Authorization Code guide shows that with two clients.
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

        await applications.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = "my-device",
            ClientType = ClientTypes.Public,   // anyone can take a device apart, so no secret
            Permissions =
            {
                Permissions.Endpoints.DeviceAuthorization,
                Permissions.Endpoints.Token,
                Permissions.GrantTypes.DeviceCode,
                Permissions.GrantTypes.RefreshToken,
                Permissions.Prefixes.Scope + Scopes.Profile,
                Permissions.Prefixes.Scope + "api",
            },
        });
    }
}
