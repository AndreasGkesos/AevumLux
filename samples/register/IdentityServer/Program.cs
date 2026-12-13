// A small identity server where people create their own account and sign in. Run: dotnet run (http://localhost:5200)
// Program.cs sets the server up. Seed.cs registers the clients. OAuthEndpoints.cs has the OAuth addresses, AccountEndpoints.cs the pages a person uses.
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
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
        options.Cookie.Name = "Register.Server";
    });
builder.Services.AddAntiforgery(options => options.Cookie.Name = "Register.Server.Antiforgery");

// Creating accounts and guessing passwords both work by trying again and again, so slow that down.
// Each address may try 10 times a minute. Behind a proxy, make sure this sees the visitor's address.
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy("accounts", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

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
            .SetTokenEndpointUris("/connect/token")
            .SetEndSessionEndpointUris("/connect/logout");   // sign-out: the app sends the browser here

        options.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();

        // The scopes this server knows, in addition to openid.
        options.RegisterScopes(Scopes.Profile, Scopes.Email);

        // New keys on every start, so a restart invalidates all tokens. Use certificates in production.
        options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();

        // PKCE with SHA-256 only. "plain" would send the verifier itself in the first request.
        options.Configure(server => server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

        options.UseAspNetCore()
            .EnableAuthorizationEndpointPassthrough()   // we handle /authorize below
            .EnableTokenEndpointPassthrough()           // and /token
            .EnableEndSessionEndpointPassthrough()      // and /logout
            .DisableTransportSecurityRequirement();     // plain HTTP: local development only
    });

var app = builder.Build();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();

await app.SeedAsync();      // Seed.cs: the clients
app.MapOAuthEndpoints();    // OAuthEndpoints.cs: what the app's sign-in library talks to
app.MapAccountEndpoints();  // AccountEndpoints.cs: create an account, confirm the email, sign in

app.Run();
