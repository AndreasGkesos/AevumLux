// A server-side web app where people create an account, sign in and sign out.
// Run: dotnet run, then open http://localhost:7890
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:7890");
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(options => options.Cookie.Name = "Register.WebApp.Antiforgery");

builder.AddLogin();   // Login.cs: how the app signs people in

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// Anyone may open the start page. It looks different for a person who is signed in.
app.MapGet("/", StartPage.Show);

// Both start the login. The handler creates state, nonce and the PKCE code_verifier, keeps them in
// short-lived cookies and redirects to /authorize. RedirectUri is where the person lands afterwards.
app.MapGet("/signin", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }));

app.MapGet("/signup", () => Results.Challenge(new AuthenticationProperties(
    new Dictionary<string, string?> { ["screen_hint"] = "signup" }) { RedirectUri = "/" }));

// A POST with a token, so another site can't sign people out by linking to this address.
app.MapPost("/signout", async (HttpContext http, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(http))
        return Results.BadRequest();

    // Two sessions end: this app's cookie, and the provider's. The OpenIdConnect scheme sends the
    // browser to the provider's sign-out address, which sends it back to /signout-callback-oidc and then to "/".
    return Results.SignOut(
        new AuthenticationProperties { RedirectUri = "/" },
        [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
});

app.Run();
