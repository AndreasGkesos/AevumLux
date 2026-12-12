// An identity server for the Device Code flow, built on OpenIddict. Run: dotnet run (http://localhost:5200)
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

    await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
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

// The page the person opens on their phone or computer. They sign in, type the code and approve.
app.MapMethods("/connect/verify", ["GET", "POST"], async (HttpContext http, IAntiforgery antiforgery, IOpenIddictScopeManager scopes) =>
{
    // Not signed in yet: show the login page, then come back here.
    var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    if (Users.FindById(session.Principal?.FindFirstValue(Claims.Subject)) is not { } user)
    {
        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = "/connect/verify" + http.Request.QueryString },
            [CookieAuthenticationDefaults.AuthenticationScheme]);
    }

    // No code yet: ask for it.
    if (string.IsNullOrEmpty(http.GetOpenIddictServerRequest()?.UserCode))
        return VerifyPage.AskCode(antiforgery.GetAndStoreTokens(http));

    // OpenIddict looks the code up. For a wrong or expired one there is no client_id.
    var pending = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    var clientId = pending.Principal?.GetClaim(Claims.ClientId);
    if (string.IsNullOrEmpty(clientId))
        return VerifyPage.AskCode(antiforgery.GetAndStoreTokens(http), failed: true);

    var userCode = http.GetOpenIddictServerRequest()!.UserCode!;
    var decision = http.Request.HasFormContentType ? http.Request.Form["decision"].ToString() : "";

    // Never approve just because a link was opened: ask the person, naming who wants access.
    if (decision.Length == 0)
        return VerifyPage.Confirm(antiforgery.GetAndStoreTokens(http), userCode, clientId, pending.Principal!.GetScopes());

    if (!await antiforgery.IsRequestValidAsync(http))
        return Results.BadRequest();

    if (decision != "approve")
    {
        // The device's next poll gets access_denied.
        return Results.Forbid(
            new AuthenticationProperties { RedirectUri = "/connect/done" },
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    // What the tokens will say about the user.
    var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
    identity.SetClaim(Claims.Subject, user.Id);
    identity.SetClaim(Claims.Name, user.Name);
    identity.SetScopes(pending.Principal!.GetScopes());   // what the device asked for

    var resources = new List<string>();
    await foreach (var resource in scopes.ListResourcesAsync(identity.GetScopes()))
        resources.Add(resource);
    identity.SetResources(resources);

    identity.SetDestinations(claim => claim.Type == Claims.Name && !identity.HasScope(Scopes.Profile)
        ? []
        : [Destinations.AccessToken, Destinations.IdentityToken]);

    return Results.SignIn(new ClaimsPrincipal(identity),
        new AuthenticationProperties { RedirectUri = "/connect/done" },
        OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
});

app.MapGet("/connect/done", () => "Done. You can close this window and go back to your device.");

// The device polls here. OpenIddict itself answers authorization_pending until the person approves.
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
