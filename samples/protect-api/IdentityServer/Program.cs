// An identity server that issues the tokens the API in this sample checks. Run: dotnet run (http://localhost:5200)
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

builder.Services.AddDbContext<DbContext>(options =>
{
    options.UseInMemoryDatabase("identity");
    options.UseOpenIddict();
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.Cookie.Name = "ProtectApi.Server";   // cookies ignore ports, so each program needs its own name
    });
builder.Services.AddAntiforgery(options => options.Cookie.Name = "ProtectApi.Server.Antiforgery");

builder.Services.AddOpenIddict()
    .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<DbContext>().DisableBulkOperations())
    .AddServer(options =>
    {
        options.SetAuthorizationEndpointUris("/connect/authorize")
            .SetTokenEndpointUris("/connect/token");

        // Programs get tokens for themselves (client credentials); people sign in (authorization code).
        options.AllowClientCredentialsFlow();
        options.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();

        // The permissions an app may ask for. Two small ones, so you can see one allowed and one refused.
        options.RegisterScopes(Scopes.Profile, "orders.read", "orders.write", "billing.read");

        options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
        options.Configure(server => server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

        // Access tokens as readable, signed JWTs, so the API can check them with the public key.
        options.DisableAccessTokenEncryption();

        options.UseAspNetCore()
            .EnableAuthorizationEndpointPassthrough()
            .EnableTokenEndpointPassthrough()
            .DisableTransportSecurityRequirement();   // plain HTTP: local development only
    });

var app = builder.Build();
app.UseAuthentication();

await app.SeedAsync();      // Seed.cs: the APIs, scopes and clients
app.MapEndpoints();         // Endpoints.cs: the login page and the OAuth addresses

app.Run();
