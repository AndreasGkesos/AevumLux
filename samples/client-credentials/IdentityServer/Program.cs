// An identity server for services, with no users and no login page. Run: dotnet run (http://localhost:5200)
// Program.cs sets the server up. Seed.cs registers the APIs, scopes and programs. Endpoints.cs has the one address a service needs, the token endpoint.
using Microsoft.AspNetCore;
using Microsoft.EntityFrameworkCore;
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
        options.RegisterScopes("api", "api2");

        options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();   // use certificates in production
        options.DisableAccessTokenEncryption();                         // readable, signed JWTs

        options.UseAspNetCore()
            .EnableTokenEndpointPassthrough()
            .DisableTransportSecurityRequirement();       // plain HTTP: local development only
    });

var app = builder.Build();

await app.SeedAsync();      // Seed.cs: the APIs, scopes and programs
app.MapEndpoints();         // Endpoints.cs: the token endpoint

app.Run();
