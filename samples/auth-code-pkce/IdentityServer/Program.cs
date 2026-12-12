// A small identity server built on OpenIddict. Run: dotnet run (http://localhost:5200)
using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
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
        options.RegisterScopes(Scopes.Profile, "api");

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

// What you would set up in an admin screen: the API's scope and the client.
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;

    // The scope "api" gives access to the resource "api", which becomes the token's "aud".
    await services.GetRequiredService<IOpenIddictScopeManager>().CreateAsync(new OpenIddictScopeDescriptor
    {
        Name = "api",
        Resources = { "api" },
    });

    var applications = services.GetRequiredService<IOpenIddictApplicationManager>();

    // Everything both clients may do. Anything not listed is refused.
    static OpenIddictApplicationDescriptor Client(string id, string type) => new()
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
            Permissions.Prefixes.Scope + "api",
        },
    };

    // A single-page app can't keep a secret: anyone can read its code.
    await applications.CreateAsync(Client("my-app", ClientTypes.Public));

    // A web app with a server can, and should prove who it is with one.
    var web = Client("my-web", ClientTypes.Confidential);
    web.ClientSecret = "my-web-secret";   // in real life long, random and kept out of source control
    await applications.CreateAsync(web);
}

// OpenIddict has already checked client_id, redirect_uri, scopes and PKCE when this runs.
app.MapMethods("/connect/authorize", ["GET", "POST"], async (HttpContext http, IOpenIddictScopeManager scopes) =>
{
    var request = http.GetOpenIddictServerRequest()!;
    // A full server also honours prompt=login and prompt=none; this short one ignores them.

    // Not signed in yet: show the login page, then come back to this same request.
    var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    if (Users.FindById(session.Principal?.FindFirstValue(Claims.Subject)) is not { } user)
    {
        var parameters = http.Request.HasFormContentType ? http.Request.Form.ToList() : http.Request.Query.ToList();
        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = http.Request.Path + QueryString.Create(parameters) },
            [CookieAuthenticationDefaults.AuthenticationScheme]);
    }

    // What the tokens will say about the user.
    var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
    identity.SetClaim(Claims.Subject, user.Id);
    identity.SetClaim(Claims.Name, user.Name);
    identity.SetScopes(request.GetScopes());

    var resources = new List<string>();
    await foreach (var resource in scopes.ListResourcesAsync(identity.GetScopes()))
        resources.Add(resource);
    identity.SetResources(resources);

    // Which claims go into which token. The name goes out only if "profile" was asked for.
    identity.SetDestinations(claim => claim.Type == Claims.Name && !identity.HasScope(Scopes.Profile)
        ? []
        : [Destinations.AccessToken, Destinations.IdentityToken]);

    // OpenIddict creates the code and redirects back to the app.
    return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
});

// OpenIddict has already checked the code and code_verifier, or the refresh token.
app.MapPost("/connect/token", async (HttpContext http) =>
{
    var principal = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal!;

    // The user may have been removed since signing in.
    if (Users.FindById(principal.GetClaim(Claims.Subject)) is null)
    {
        return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
});

app.MapGet("/login", (HttpContext http, IAntiforgery antiforgery, string? returnUrl) =>
    LoginPage.Show(antiforgery.GetAndStoreTokens(http), returnUrl ?? "/"));

app.MapPost("/login", async (HttpContext http, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(http))   // stops another site from submitting this form
        return Results.BadRequest();

    var form = await http.Request.ReadFormAsync();
    var returnUrl = form["returnUrl"].ToString();

    if (Users.Find(form["username"].ToString(), form["password"].ToString()) is not { } user)
        return LoginPage.Show(antiforgery.GetAndStoreTokens(http), returnUrl, failed: true);

    var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
    identity.AddClaim(new Claim(Claims.Subject, user.Id));
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

    // Only ever back to a page of this server, never to an address someone slipped into the link.
    return Results.LocalRedirect(IsLocalPath(returnUrl) ? returnUrl : "/");
});

// A local path starts with one slash. Empty, "//host" and full addresses would make LocalRedirect throw.
static bool IsLocalPath(string url) =>
    url.Length > 0 && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));

app.Run();
