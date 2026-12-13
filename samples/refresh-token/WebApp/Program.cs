// The web app from Authorization Code + PKCE, now renewing its access token with the refresh token.
// Run: dotnet run, then open http://localhost:7890
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:7890");
builder.Services.AddHttpClient();
builder.Services.AddAuthorization();

builder.AddLogin();   // Login.cs: how the app signs people in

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
