// A server-side web app that signs users in with Authorization Code + PKCE and calls an API.
// Run: dotnet run, then open http://localhost:7890
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:7890");
builder.Services.AddHttpClient();
builder.Services.AddAuthorization();

builder.Services
    .AddAuthentication(options =>
    {
        // Your own session is a cookie. The provider is only asked when there is none.
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(options => options.Cookie.Name = "MyAuth.WebApp")   // not the server's cookie name
    .AddOpenIdConnect(options =>
    {
        options.Authority = "http://localhost:5200";   // your provider's issuer URL
        options.ClientId = "my-web";
        // Keep a real secret out of source control: dotnet user-secrets init, then dotnet user-secrets set Oidc:ClientSecret <value>
        options.ClientSecret = builder.Configuration["Oidc:ClientSecret"] ?? "my-web-secret";
        options.CallbackPath = "/callback";            // must match the registered redirect URI

        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;

        options.Scope.Clear();
        options.Scope.Add("openid");          // who signed in
        options.Scope.Add("profile");         // their name
        options.Scope.Add("offline_access");  // a refresh token
        options.Scope.Add("api");             // your API

        options.SaveTokens = true;            // keep the tokens in the session
        options.MapInboundClaims = false;     // keep claim names as the provider sends them
        options.TokenValidationParameters.NameClaimType = "name";

        // Only for local development on plain HTTP. Leave these out in production.
        options.RequireHttpsMetadata = false;
        options.NonceCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

        // The provider redirected back with an error, or the code could not be exchanged.
        options.Events.OnRemoteFailure = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
            logger.LogWarning(context.Failure, "Sign-in failed");
            // Don't echo the provider's text into your page. Send the user somewhere to try again.
            context.Response.Redirect("/signin-failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// Any protected page starts the login. The handler creates state, nonce and the PKCE
// code_verifier, keeps them in short-lived cookies and redirects to /authorize.
app.MapGet("/", (HttpContext http) => $"Signed in as {http.User.Identity?.Name} ({http.User.FindFirst("sub")?.Value})")
    .RequireAuthorization();

app.MapGet("/signin-failed", () => "Sign-in failed. Open / to try again.");

app.MapGet("/call-api", async (HttpContext http, IHttpClientFactory clients) =>
{
    var accessToken = await http.GetTokenAsync("access_token");

    var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:5100/orders");
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    var response = await clients.CreateClient().SendAsync(request);

    // 401: the token is missing, expired or not meant for this API. 403: it lacks a permission.
    return Results.Text($"API answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}).RequireAuthorization();

app.Run();
