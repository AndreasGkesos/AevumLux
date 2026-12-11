// An identity server for services, with no users and no login page. Run: dotnet run (http://localhost:5200)
using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5200");

// In memory: forgotten on restart. A real server uses a database.
builder.Services.AddDbContext<DbContext>(options =>
{
    options.UseInMemoryDatabase("identity");
    options.UseOpenIddict();
});

builder.Services.AddOpenIddict()
    .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<DbContext>().DisableBulkOperations())
    .AddServer(options =>
    {
        options.SetTokenEndpointUris("/connect/token");   // the only endpoint a service needs
        options.AllowClientCredentialsFlow();
        options.RegisterScopes("api");

        options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();   // use certificates in production
        options.DisableAccessTokenEncryption();                         // readable, signed JWTs

        options.UseAspNetCore()
            .EnableTokenEndpointPassthrough()
            .DisableTransportSecurityRequirement();       // plain HTTP: local development only
    });

var app = builder.Build();

// What you would set up in an admin screen: the API's scope and the service's credentials.
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;

    await services.GetRequiredService<IOpenIddictScopeManager>().CreateAsync(new OpenIddictScopeDescriptor
    {
        Name = "api",
        Resources = { "api" },   // becomes the token's "aud"
    });

    await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
    {
        ClientId = "my-worker",
        // OpenIddict stores only a hash of this. In real life, generate a long random one.
        ClientSecret = "my-worker-secret",
        ClientType = ClientTypes.Confidential,
        Permissions =
        {
            Permissions.Endpoints.Token,
            Permissions.GrantTypes.ClientCredentials,
            Permissions.Prefixes.Scope + "api",
        },
    });
}

// OpenIddict has already checked the client_id, the secret and the scopes when this runs.
app.MapPost("/connect/token", async (HttpContext http, IOpenIddictScopeManager scopes) =>
{
    var request = http.GetOpenIddictServerRequest()!;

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

app.Run();
