using System.Security.Claims;
using AevumLux.TestIdentityServer;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

const string CookieScheme = "TestIdentityServerCookie";

var builder = WebApplication.CreateBuilder(args);

// Every scenario file under Scenarios/ is loaded and its clients registered together at
// startup — the server runs once, permanently, with every scenario's client simultaneously
// available. Switching what you're testing is done entirely via AevumLux's own scenario
// picker, never by restarting this process or setting an environment variable.
var scenariosDirectory = Path.Combine(AppContext.BaseDirectory, "Scenarios");
var allScenarios = ScenarioLoader.LoadAll(scenariosDirectory);
var allClients = allScenarios.SelectMany(s => s.Clients).ToList();
var clientsById = allClients.ToDictionary(c => c.ClientId);

builder.Services.AddDbContext<IdentityServerDbContext>(options =>
{
    options.UseInMemoryDatabase("AevumLuxTestIdentityServer");
    options.UseOpenIddict();
});

// Device Code's verification step relies on OpenIddict correlating a user_code with the
// browser's already-authenticated session — that correlation is built on top of a real
// authentication scheme, not something OpenIddict validates standalone. A minimal cookie
// scheme (no ASP.NET Identity, no real user store — this is still a test IdP with one fixed
// test user) is the smallest way to give it that "already signed in" session to work with.
// Protects the device approval form: the Allow button must come from the page this server showed.
builder.Services.AddAntiforgery();

builder.Services.AddAuthentication(CookieScheme)
    .AddCookie(CookieScheme, options =>
    {
        options.LoginPath = "/connect/verify";
        options.Cookie.Name = "AevumLuxTestIdentityServer.Session";
    });

builder.Services.AddOpenIddict()
    .AddCore(options =>
    {
        // The in-memory database can't run bulk updates, so without this the tokens of a reused
        // code or refresh token are never revoked.
        options.UseEntityFrameworkCore().UseDbContext<IdentityServerDbContext>().DisableBulkOperations();
    })
    .AddServer(options =>
    {
        options.SetAuthorizationEndpointUris("/connect/authorize")
            .SetTokenEndpointUris("/connect/token")
            .SetDeviceAuthorizationEndpointUris("/connect/device")
            .SetEndUserVerificationEndpointUris("/connect/verify")
            .SetUserInfoEndpointUris("/connect/userinfo")
            .SetIntrospectionEndpointUris("/connect/introspect")
            .SetRevocationEndpointUris("/connect/revoke");

        options.AllowClientCredentialsFlow();
        options.AllowAuthorizationCodeFlow();
        options.AllowRefreshTokenFlow();
        options.AllowDeviceAuthorizationFlow();

        // Implicit and ROPC ("password") are both still natively supported by OpenIddict —
        // this is a general-purpose OAuth/OIDC library, not an opinionated one — but neither
        // is enabled by real-world identity providers by default anymore, and OAuth 2.1
        // removes them from the spec entirely. They're wired up per-client below (only
        // scenario clients that opt in via GrantTypes get them) purely so Flow Simulator can
        // make a real call and demonstrate, in the UI, exactly why each is discouraged.
        options.AllowImplicitFlow();
        options.AllowPasswordFlow();

        options.RequireProofKeyForCodeExchange();

        // OAuth 2.1 allows only S256. "plain" sends the verifier itself, which defeats the point.
        options.Configure(serverOptions => serverOptions.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

        // Deliberately issues a bad ID token for the clients that ask for one, so the client's
        // checks have something to catch. Runs after OpenIddict has prepared the token's claims
        // and before it is signed.
        options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
            .UseInlineHandler(context =>
            {
                if (context.IdentityTokenPrincipal is { } idToken
                    && context.Request?.ClientId is { } clientId
                    && clientsById.TryGetValue(clientId, out var client)
                    && client.ExtraIdTokenAudience is { } other)
                {
                    idToken.SetAudiences(clientId, other);
                    idToken.SetClaim("azp", other);
                }

                return default;
            })
            .SetOrder(OpenIddictServerHandlers.GenerateIdentityToken.Descriptor.Order - 1));

        // Entra-style access tokens: the permissions travel in "scp" and the roles in "roles",
        // and there is no "scope" claim. An API that only reads "scope" rejects them.
        options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
            .UseInlineHandler(context =>
            {
                if (context.AccessTokenPrincipal is { } accessToken
                    && context.Request?.ClientId is { } clientId
                    && clientsById.TryGetValue(clientId, out var client)
                    && client.ScopeAsScp)
                {
                    var scopes = accessToken.GetScopes();
                    accessToken.SetScopes();
                    accessToken.SetClaim("scp", string.Join(' ', scopes));
                    accessToken.SetClaims("roles", [.. client.Roles]);
                }

                return default;
            })
            .SetOrder(OpenIddictServerHandlers.GenerateAccessToken.Descriptor.Order - 1));

        // Says in the token response which scopes were really granted.
        options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
            .UseInlineHandler(context =>
            {
                if (context.EndpointType == OpenIddictServerEndpointType.Token
                    && context.AccessTokenPrincipal is { } accessToken
                    && context.Request?.ClientId is { } clientId
                    && clientsById.TryGetValue(clientId, out var client)
                    && client.GrantedScopes is not null)
                {
                    context.Response.Scope = string.Join(' ', client.GrantedScopes);
                }

                return default;
            })
            .SetOrder(OpenIddictServerHandlers.GenerateAccessToken.Descriptor.Order - 1));

        // A device_code and user_code with their own, shorter life.
        options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
            .UseInlineHandler(context =>
            {
                if (context.EndpointType == OpenIddictServerEndpointType.DeviceAuthorization
                    && context.Request?.ClientId is { } clientId
                    && clientsById.TryGetValue(clientId, out var client)
                    && client.DeviceCodeLifetime is { } lifetime)
                {
                    var expires = DateTimeOffset.UtcNow + lifetime;
                    context.DeviceCodePrincipal?.SetExpirationDate(expires);
                    context.UserCodePrincipal?.SetExpirationDate(expires);
                }

                return default;
            })
            .SetOrder(OpenIddictServerHandlers.GenerateDeviceCode.Descriptor.Order - 1));

        // A client may only ask for the scopes its scenario lists. OpenIddict already holds a client to its
        // listed scopes, except openid and offline_access, which it lets any client ask for. Those two are
        // held to the list here too, so each client behaves as a provider with only its own set-up.
        void RejectUnlistedScopes(OpenIddictRequest? request, Action<string, string> reject)
        {
            if (request?.ClientId is not { } clientId || !clientsById.TryGetValue(clientId, out var client))
                return;

            var unlisted = request.GetScopes()
                .FirstOrDefault(scope => scope is Scopes.OpenId or Scopes.OfflineAccess && !client.AllowedScopes.Contains(scope));
            if (unlisted is not null)
                reject(Errors.InvalidScope, $"The client '{clientId}' is not allowed to use the '{unlisted}' scope.");
        }

        const int AfterOpenIddictChecks = 10_000_000;
        options.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(handler => handler
            .UseInlineHandler(context => { RejectUnlistedScopes(context.Request, (e, d) => context.Reject(e, d)); return default; })
            .SetOrder(AfterOpenIddictChecks));
        options.AddEventHandler<OpenIddictServerEvents.ValidateTokenRequestContext>(handler => handler
            .UseInlineHandler(context => { RejectUnlistedScopes(context.Request, (e, d) => context.Reject(e, d)); return default; })
            .SetOrder(AfterOpenIddictChecks));
        options.AddEventHandler<OpenIddictServerEvents.ValidateDeviceAuthorizationRequestContext>(handler => handler
            .UseInlineHandler(context => { RejectUnlistedScopes(context.Request, (e, d) => context.Reject(e, d)); return default; })
            .SetOrder(AfterOpenIddictChecks));

        // Server-wide default (15 minutes) — individual clients can override this on their own
        // issued tokens via ClaimsIdentity.SetAccessTokenLifetime at sign-in time (see
        // ApplyAccessTokenLifetimeOverride below), which is what lets cc-expired-tokens get a
        // 1-second lifetime while every other client on this same running server keeps the
        // normal one.
        options.SetAccessTokenLifetime(TimeSpan.FromMinutes(15));

        options.AddEphemeralEncryptionKey();
        options.AddEphemeralSigningKey();

        // Access tokens are encrypted (JWE) by default in OpenIddict, which is the right
        // production default but makes them opaque — unreadable by JWT Decoder/Claims
        // Inspector/Token Validator, or any JWT tool. Since this server exists specifically
        // to produce tokens for AevumLux to inspect, issue plain signed JWTs instead.
        options.DisableAccessTokenEncryption();

        // Local test/demo server only — never do this in a real deployment.
        // Lets scenario batch scripts and curl-based testing hit plain HTTP without cert trust setup.
        options.UseAspNetCore()
            .DisableTransportSecurityRequirement()
            .EnableAuthorizationEndpointPassthrough()
            .EnableTokenEndpointPassthrough()
            .EnableEndUserVerificationEndpointPassthrough()
            .EnableUserInfoEndpointPassthrough();
    });

var app = builder.Build();

await SeedAllScenariosAsync(app, allClients);

// The pages this server shows must not be framed by another site (clickjacking on Allow) or cached.
app.Use(async (httpContext, next) =>
{
    httpContext.Response.Headers.XFrameOptions = "DENY";
    httpContext.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
    httpContext.Response.OnStarting(() =>
    {
        if (httpContext.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            httpContext.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    });
    await next();
});

// What a single-page app needs from a provider: its public endpoints answer the origins the scenarios list.
// These are the origins of all clients together, as providers that keep one list for the whole server.
var corsOrigins = allClients.SelectMany(c => c.CorsOrigins).ToHashSet(StringComparer.Ordinal);
app.Use(async (httpContext, next) =>
{
    var origin = httpContext.Request.Headers.Origin.ToString();
    var path = httpContext.Request.Path;
    var isBrowserEndpoint = path.StartsWithSegments("/.well-known") || path == "/connect/token" || path == "/connect/userinfo";
    if (origin.Length == 0 || !isBrowserEndpoint || !corsOrigins.Contains(origin))
    {
        await next();
        return;
    }

    httpContext.Response.Headers.AccessControlAllowOrigin = origin;
    httpContext.Response.Headers.Vary = "Origin";

    // The browser's question before a request with an Authorization header.
    if (HttpMethods.IsOptions(httpContext.Request.Method))
    {
        httpContext.Response.Headers.AccessControlAllowMethods = "GET, POST";
        httpContext.Response.Headers.AccessControlAllowHeaders = "authorization, content-type";
        httpContext.Response.Headers.AccessControlMaxAge = "600";
        httpContext.Response.StatusCode = StatusCodes.Status204NoContent;
        return;
    }

    await next();
});

// Runs before OpenIddict, which would otherwise refuse the request in plain text.
app.Use(async (httpContext, next) =>
{
    var query = httpContext.Request.Query;
    if (httpContext.Request.Path == "/connect/authorize"
        && clientsById.TryGetValue(query["client_id"].ToString(), out var client)
        && client.ShowErrorPage
        && !client.RedirectUris.Contains(query["redirect_uri"].ToString()))
    {
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        httpContext.Response.ContentType = "text/html; charset=utf-8";
        await httpContext.Response.WriteAsync(ErrorPage.Render(
            Errors.InvalidRequest,
            "The specified 'redirect_uri' is not valid for this client application.",
            query["redirect_uri"].ToString()));
        return;
    }

    await next();
});

app.UseAuthentication();

// The person a client signs in is described in that client's scenario file (testUsername, testPassword,
// testUserId, testName, testEmail). The server has no user of its own: what the file says is what the
// login page checks and what the tokens carry. A client without one has nobody to sign in.
TestUser? UserFor(string? clientId)
{
    if (clientId is null || !clientsById.TryGetValue(clientId, out var client) || client.TestUsername is null)
        return null;

    return new TestUser(
        client.TestUsername,
        client.TestPassword ?? throw new InvalidOperationException($"Client {clientId} has a testUsername but no testPassword."),
        client.TestUserId ?? throw new InvalidOperationException($"Client {clientId} has a testUsername but no testUserId."),
        client.TestName,
        client.TestEmail);
}

IResult NoTestUser(string? clientId) =>
    Results.Text($"The scenario file of client '{clientId}' describes no test user (testUsername, testPassword, testUserId), so nobody can sign in.", statusCode: StatusCodes.Status400BadRequest);

app.MapMethods("/connect/authorize", ["GET", "POST"], async (HttpContext httpContext) =>
{
    var request = httpContext.GetOpenIddictServerRequest()
        ?? throw new InvalidOperationException("The OpenIddict request cannot be retrieved.");

    // This is a test IdP with no real user store — but it does show a real login page and
    // require real form input, so the "user authenticates" step in Authorization Code /
    // Implicit is visible and felt, not an instant invisible auto-sign-in. Consent is still
    // always granted once credentials check out; there's no separate consent screen.
    if (UserFor(request.ClientId) is not { } user)
        return NoTestUser(request.ClientId);

    if (httpContext.Request.Method == HttpMethods.Get)
        return Results.Content(LoginPage.Render(httpContext.Request.QueryString.Value ?? "", user.Username, user.Password, offerDecline: OffersDecline(request.ClientId)), "text/html; charset=utf-8");

    var form = await httpContext.Request.ReadFormAsync();

    // The person pressed Cancel. OpenIddict sends the browser back to the redirect URI with the error and the state.
    if (form["decline"] == "1" && clientsById.TryGetValue(request.ClientId ?? "", out var decliner) && decliner.OfferDecline)
        return Results.Forbid(DeclineProperties("The user did not allow the app to sign them in."), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    if (form["username"] != user.Username || form["password"] != user.Password)
        return Results.Content(LoginPage.Render(httpContext.Request.QueryString.Value ?? "", user.Username, user.Password, invalidAttempt: true, offerDecline: OffersDecline(request.ClientId)), "text/html; charset=utf-8");

    var identity = NewUserIdentity(user, GrantedScopesFor(request));
    identity.SetResources("api"); // maps to the "aud" claim — real IdPs virtually always set one.
    ApplyAccessTokenLifetimeOverride(identity, request.ClientId);
    ApplyOtherLifetimeOverrides(identity, request.ClientId);

    foreach (var claim in identity.Claims)
        claim.SetDestinations(Destinations.AccessToken, Destinations.IdentityToken);

    return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
});

app.MapMethods("/connect/verify", ["GET", "POST"], async (HttpContext httpContext) =>
{
    // Device Code's verification step: a real person would visit this URL on a second device,
    // sign in, and type in the user_code shown on the first device. This test IdP shows the
    // same login page as /connect/authorize (fixed test credentials, no real user store) so
    // that step is visible/felt instead of being auto-approved invisibly.
    //
    // OpenIddict correlates a user_code with a pending device authorization by reading it off
    // an authenticated request — it needs the browser to already be signed in via a real
    // authentication scheme (the cookie scheme registered above), then re-validates that
    // correlation itself when this endpoint calls AuthenticateAsync(OpenIddict's own scheme).
    // That's why credential check (cookie sign-in) and user_code check (OpenIddict's own) are
    // two separate steps here, matching OpenIddict's own device-flow sample pattern.
    //
    // Like a real provider, the person then sees an approval screen ("Allow this device?") and
    // chooses Allow or Cancel. The two buttons post a form to this same endpoint with decision=allow
    // or decision=deny in its body. Only a POST carrying the antiforgery token can decide anything:
    // opening a link (a GET) can show the page and never approve.
    var isPost = httpContext.Request.Method == HttpMethods.Post;
    var form = isPost ? await httpContext.Request.ReadFormAsync() : null;
    var decision = form?["decision"].ToString();

    if (form is not null && string.IsNullOrEmpty(decision))
    {
        // The code typed in says which device, and so which scenario and which person, this is for.
        var pendingDevice = await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var signingInUser = UserFor(pendingDevice.Principal?.GetClaim(Claims.ClientId));
        if (signingInUser is null || form["username"] != signingInUser.Username || form["password"] != signingInUser.Password)
            return Results.Content(LoginPage.Render(httpContext.Request.QueryString.Value ?? "", null, null, invalidAttempt: true, requireUserCode: true), "text/html; charset=utf-8");

        var sessionIdentity = new ClaimsIdentity(authenticationType: CookieScheme);
        sessionIdentity.AddClaim(new Claim(Claims.Subject, signingInUser.Subject));
        await httpContext.SignInAsync(CookieScheme, new ClaimsPrincipal(sessionIdentity));

        return Results.Redirect($"/connect/verify?user_code={Uri.EscapeDataString(form["user_code"].ToString())}");
    }

    var request = httpContext.GetOpenIddictServerRequest()
        ?? throw new InvalidOperationException("The OpenIddict request cannot be retrieved.");

    // Not signed in yet (first visit, or the POST above hasn't happened) — show the login +
    // code entry page. Once signed in via the cookie scheme, OpenIddict's own middleware
    // handles correlating request.UserCode with a pending device authorization.
    var cookieAuthentication = await httpContext.AuthenticateAsync(CookieScheme);
    if (!cookieAuthentication.Succeeded || string.IsNullOrEmpty(request.UserCode))
        return Results.Content(LoginPage.Render(httpContext.Request.QueryString.Value ?? "", null, null, requireUserCode: true), "text/html; charset=utf-8");

    // Signed in AND a user_code is present — ask OpenIddict itself whether that code matches
    // a real pending device authorization. For an unknown or expired code AuthenticateAsync
    // still "succeeds", with an empty principal, so Succeeded alone proves nothing: only a
    // genuine code carries the client_id of the device that requested it. Signing in without
    // that check throws ArgumentNullException while OpenIddict tries to redeem the code.
    var deviceAuthentication = await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    var deviceClientId = deviceAuthentication.Principal?.GetClaim(Claims.ClientId);

    if (string.IsNullOrEmpty(deviceClientId))
        return Results.Content(LoginPage.Render("", null, null, invalidAttempt: true, requireUserCode: true), "text/html; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);

    // A valid code and no decision yet: ask the person to allow or refuse.
    if (string.IsNullOrEmpty(decision))
    {
        var deviceName = clientsById.TryGetValue(deviceClientId, out var deviceClient) ? deviceClient.DisplayName : deviceClientId;
        var antiforgeryToken = httpContext.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(httpContext).RequestToken!;
        return Results.Content(ConsentPage.Render(request.UserCode!, deviceName, deviceAuthentication.Principal!.GetScopes(), antiforgeryToken), "text/html; charset=utf-8");
    }

    if (!await httpContext.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(httpContext) || decision is not ("allow" or "deny"))
        return Results.Text("This approval request is not valid. Go back to the device and start again.", statusCode: StatusCodes.Status400BadRequest);

    // The person pressed Cancel: the device's next poll answers access_denied.
    if (decision == "deny")
        return Results.Forbid(DeclineProperties("The user refused to let the device sign in."), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    // The verification request carries only the user code; the scopes are those the device asked for.
    if (UserFor(deviceClientId) is not { } deviceUser)
        return NoTestUser(deviceClientId);
    var identity = NewUserIdentity(deviceUser, deviceAuthentication.Principal!.GetScopes());
    identity.SetResources("api"); // maps to the "aud" claim — real IdPs virtually always set one.
    ApplyAccessTokenLifetimeOverride(identity, deviceClientId);

    foreach (var claim in identity.Claims)
        claim.SetDestinations(Destinations.AccessToken);

    return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
});

// UserInfo: claims about the user behind an access token (OpenID Connect Core 5.3). Introspection
// and revocation need no handler here, OpenIddict answers them itself.
app.MapMethods("/connect/userinfo", ["GET", "POST"], async (HttpContext httpContext) =>
{
    var principal = (await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal;
    if (principal is null || !principal.HasScope(Scopes.OpenId))
    {
        return Results.Json(
            new { error = Errors.InsufficientScope, error_description = "UserInfo needs an access token that was issued with the openid scope." },
            statusCode: StatusCodes.Status403Forbidden);
    }

    var claims = new Dictionary<string, string>();
    foreach (var type in new[] { Claims.Subject, Claims.Name, Claims.Email })
    {
        if (principal.GetClaim(type) is { Length: > 0 } value)
            claims[type] = value;
    }

    return Results.Json(claims);
});

app.MapPost("/connect/token", async (HttpContext httpContext) =>
{
    var request = httpContext.GetOpenIddictServerRequest()
        ?? throw new InvalidOperationException("The OpenIddict request cannot be retrieved.");

    if (request.IsDeviceCodeGrantType())
    {
        // OpenIddict restores the ClaimsPrincipal that was signed in against this device_code's
        // authorization when /connect/verify approved it. If the user hasn't hit /connect/verify
        // yet, OpenIddict itself returns authorization_pending before this branch ever runs.
        var principal = (await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal
            ?? throw new InvalidOperationException("The authentication principal could not be retrieved.");

        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    if (request.IsPasswordGrantType())
    {
        // OpenIddict has already validated client_id/client_secret before this handler runs.
        // What's left to demonstrate is the anti-pattern itself: the client app collected the
        // user's raw username/password directly (see FlowSimulatorViewModel) and is posting
        // them straight to the token endpoint — the user never interacts with the identity
        // provider at all. That's exactly the property real IdPs and OAuth 2.1 moved away from.

        // The person is the one this client's scenario file describes.
        if (UserFor(request.ClientId) is not { } passwordUser || request.Username != passwordUser.Username || request.Password != passwordUser.Password)
            return Results.BadRequest(new { error = Errors.InvalidGrant, error_description = "Invalid username or password." });

        var identity = NewUserIdentity(passwordUser, request.GetScopes());
        identity.SetResources("api"); // maps to the "aud" claim — real IdPs virtually always set one.
        ApplyAccessTokenLifetimeOverride(identity, request.ClientId);

        foreach (var claim in identity.Claims)
            claim.SetDestinations(Destinations.AccessToken);

        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    if (request.IsClientCredentialsGrantType())
    {
        // OpenIddict has already validated the client_id/client_secret pair against the
        // registered application before this handler runs — an invalid secret never reaches here.
        var applicationManager = httpContext.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applicationManager.FindByClientIdAsync(request.ClientId!)
            ?? throw new InvalidOperationException("The client application could not be found.");

        var identity = NewIdentity();

        identity.SetClaim(Claims.Subject, await applicationManager.GetClientIdAsync(application));
        identity.SetClaim(Claims.Name, await applicationManager.GetDisplayNameAsync(application));
        identity.SetScopes(request.GetScopes());
        identity.SetResources("api"); // maps to the "aud" claim — real IdPs virtually always set one.
        ApplyAccessTokenLifetimeOverride(identity, request.ClientId);

        foreach (var claim in identity.Claims)
            claim.SetDestinations(Destinations.AccessToken);

        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType())
    {
        // The authorization_code/refresh_token exchange: OpenIddict has already validated the
        // code/PKCE verifier or refresh token and restored the original ClaimsPrincipal that
        // was signed in at /connect/authorize — just re-sign it in to issue new tokens.
        var principal = (await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal
            ?? throw new InvalidOperationException("The authentication principal could not be retrieved.");

        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    return Results.BadRequest(new { error = Errors.UnsupportedGrantType });
});

app.Logger.LogInformation(
    "AevumLux Test IdentityServer running with {ScenarioCount} scenarios / {ClientCount} clients loaded: {ClientIds}",
    allScenarios.Count, allClients.Count, string.Join(", ", allClients.Select(c => c.ClientId)));

app.Run();

/// <summary>True for a client whose sign-in page offers a Cancel button.</summary>
bool OffersDecline(string? clientId) =>
    clientId is not null && clientsById.TryGetValue(clientId, out var c) && c.OfferDecline;

/// <summary>An empty identity that OpenIddict will turn into tokens.</summary>
ClaimsIdentity NewIdentity() => new(
    authenticationType: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
    nameType: Claims.Name,
    roleType: Claims.Role);

/// <summary>
/// The person a scenario file describes. Like a real provider, it says who they are only as far as the
/// scopes allow: the name with "profile", the email with "email".
/// </summary>
ClaimsIdentity NewUserIdentity(TestUser user, IEnumerable<string> scopes)
{
    var granted = scopes.ToList();
    var identity = NewIdentity();
    identity.SetClaim(Claims.Subject, user.Subject);
    if (user.Name is not null && granted.Contains(Scopes.Profile))
        identity.SetClaim(Claims.Name, user.Name);
    if (user.Email is not null && granted.Contains(Scopes.Email))
        identity.SetClaim(Claims.Email, user.Email);
    identity.SetScopes(granted);
    return identity;
}

AuthenticationProperties DeclineProperties(string description) => new(new Dictionary<string, string?>
{
    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.AccessDenied,
    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
});

// The scopes asked for, cut down to what the client's scenario grants (all of them by default).
IEnumerable<string> GrantedScopesFor(OpenIddictRequest request) =>
    request.ClientId is not null && clientsById.TryGetValue(request.ClientId, out var c) && c.GrantedScopes is { } granted
        ? request.GetScopes().Where(granted.Contains)
        : request.GetScopes();

void ApplyOtherLifetimeOverrides(ClaimsIdentity identity, string? clientId)
{
    if (clientId is null || !clientsById.TryGetValue(clientId, out var client))
        return;

    if (client.AuthorizationCodeLifetime is { } code)
        identity.SetAuthorizationCodeLifetime(code);
    if (client.RefreshTokenLifetime is { } refresh)
        identity.SetRefreshTokenLifetime(refresh);
}

/// <summary>
/// Overrides the access token lifetime for a specific client's issued tokens, when that
/// client's scenario set one (e.g. cc-expired-tokens' 1 second), independent of every other
/// client's tokens on this same running server. No-op when the client has no override — those
/// tokens just use the server-wide default set via options.SetAccessTokenLifetime above.
/// </summary>
void ApplyAccessTokenLifetimeOverride(ClaimsIdentity identity, string? clientId)
{
    if (clientId is not null
        && clientsById.TryGetValue(clientId, out var client)
        && client.AccessTokenLifetime is { } lifetime)
    {
        identity.SetAccessTokenLifetime(lifetime);
    }
}

static async Task SeedAllScenariosAsync(WebApplication app, IReadOnlyList<ScenarioClient> clients)
{
    using var scope = app.Services.CreateScope();
    var context = scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>();
    await context.Database.EnsureCreatedAsync();

    var applicationManager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
    var scopeManager = scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();

    // profile and email are standard OIDC scopes; clients that may ask for openid may ask for them too.
    var allScopes = clients.SelectMany(c => c.AllowedScopes).Concat(["profile", "email"]).Distinct();
    foreach (var scopeName in allScopes)
    {
        if (await scopeManager.FindByNameAsync(scopeName) is null)
            await scopeManager.CreateAsync(new OpenIddictScopeDescriptor { Name = scopeName });
    }

    foreach (var client in clients)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = client.ClientId,
            ClientSecret = client.IsPublicClient ? null : client.ClientSecret,
            DisplayName = client.DisplayName,
            Permissions =
            {
                OpenIddictConstants.Permissions.Endpoints.Token,
                // A public client may only ask about its own tokens. Many real providers refuse it introspection altogether.
                OpenIddictConstants.Permissions.Endpoints.Introspection,
                OpenIddictConstants.Permissions.Endpoints.Revocation,
            },
        };

        if (client.IsPublicClient)
            descriptor.ClientType = ClientTypes.Public;

        foreach (var grantType in client.GrantTypes)
        {
            switch (grantType)
            {
                case "client_credentials":
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.ClientCredentials);
                    break;
                case "authorization_code":
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Authorization);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.ResponseTypes.Code);
                    descriptor.Requirements.Add(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange);
                    break;
                case "refresh_token":
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.RefreshToken);
                    break;
                case "device_code":
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.DeviceAuthorization);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.DeviceCode);
                    break;
                case "password":
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.Password);
                    break;
                case "implicit":
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Authorization);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.Implicit);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.ResponseTypes.Token);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.ResponseTypes.IdTokenToken);
                    break;
            }
        }

        foreach (var redirectUri in client.RedirectUris)
            descriptor.RedirectUris.Add(new Uri(redirectUri));

        var clientScopes = client.AllowedScopes.Contains("openid")
            ? client.AllowedScopes.Concat(["profile", "email"]).Distinct()
            : client.AllowedScopes;
        foreach (var scopeName in clientScopes)
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.Scope + scopeName);

        await applicationManager.CreateAsync(descriptor);
    }
}
