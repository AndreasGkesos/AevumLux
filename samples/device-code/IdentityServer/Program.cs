// An identity server for the Device Code flow, built on OpenIddict. Run: dotnet run (http://localhost:5200)
// Program.cs sets the server up. Seed.cs registers the API, scope and client. Endpoints.cs has the verification page and the OAuth addresses.
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5200");

// OpenIddict stores clients, scopes and tokens through Entity Framework. In memory means everything
// is forgotten on restart; a real server uses a database such as SQL Server or PostgreSQL.
builder.Services.AddDbContext<DbContext>(options =>
{
    options.UseInMemoryDatabase("identity");
    options.UseOpenIddict();
});

// The server's own sign-in session: after one login, the next app doesn't ask again.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        // Cookies ignore ports, so on localhost each program needs its own cookie name.
        options.Cookie.Name = "MyAuth.Server";
    });
builder.Services.AddAntiforgery();

builder.Services.AddOpenIddict()
    .AddCore(options =>
    {
        // DisableBulkOperations is needed only by the in-memory database.
        options.UseEntityFrameworkCore().UseDbContext<DbContext>().DisableBulkOperations();
    })
    .AddServer(options =>
    {
        options.SetDeviceAuthorizationEndpointUris("/connect/device")        // the device starts here
            .SetEndUserVerificationEndpointUris("/connect/verify")        // the person goes here
            .SetTokenEndpointUris("/connect/token");               // the device polls here

        options.AllowDeviceAuthorizationFlow();
        options.AllowRefreshTokenFlow();

        // The scopes this server knows, in addition to openid and offline_access.
        options.RegisterScopes(Scopes.Profile, "api");

        // New keys on every start, so a restart invalidates all tokens. Use certificates in production.
        options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();

        // Access tokens as readable, signed JWTs, so the API can check them with the public key.
        options.DisableAccessTokenEncryption();

        options.UseAspNetCore()
            .EnableEndUserVerificationEndpointPassthrough()    // we handle /verify below
            .EnableTokenEndpointPassthrough()           // and /token
            .DisableTransportSecurityRequirement();     // plain HTTP: local development only
    });

var app = builder.Build();
app.UseAuthentication();

await app.SeedAsync();      // Seed.cs: the API, scope and client
app.MapEndpoints();         // Endpoints.cs: the verification page and the OAuth addresses

app.Run();
