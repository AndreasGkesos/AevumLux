// A small identity server built on OpenIddict. Run: dotnet run (http://localhost:5200)
// Program.cs sets the server up. Seed.cs registers the APIs, scopes and clients. Endpoints.cs has the login page and the OAuth addresses.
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

// A browser app calls this server from its own origin, which has to be allowed.
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy =>
    policy.WithOrigins("http://localhost:7890").AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddOpenIddict()
    .AddCore(options =>
    {
        // DisableBulkOperations is needed only by the in-memory database.
        options.UseEntityFrameworkCore().UseDbContext<DbContext>().DisableBulkOperations();
    })
    .AddServer(options =>
    {
        options.SetAuthorizationEndpointUris("/connect/authorize")
            .SetTokenEndpointUris("/connect/token");

        options.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
        options.AllowRefreshTokenFlow();

        // The scopes this server knows, in addition to openid and offline_access.
        options.RegisterScopes(Scopes.Profile, "api", "api2");

        // New keys on every start, so a restart invalidates all tokens. Use certificates in production.
        options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();

        // PKCE with SHA-256 only. "plain" would send the verifier itself in the first request.
        options.Configure(server => server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

        // Access tokens as readable, signed JWTs, so the API can check them with the public key.
        options.DisableAccessTokenEncryption();

        options.UseAspNetCore()
            .EnableAuthorizationEndpointPassthrough()   // we handle /authorize below
            .EnableTokenEndpointPassthrough()           // and /token
            .DisableTransportSecurityRequirement();     // plain HTTP: local development only
    });

var app = builder.Build();
app.UseCors();
app.UseAuthentication();

await app.SeedAsync();      // Seed.cs: the scopes, APIs and clients
app.MapEndpoints();         // Endpoints.cs: the login page and the OAuth addresses

app.Run();
