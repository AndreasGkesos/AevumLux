// The API that receives the access token. Run: dotnet run (listens on http://localhost:5100)
using Microsoft.AspNetCore.Authentication.JwtBearer;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5100");

// Needed only because the SPA calls this API from the browser, from another origin.
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy =>
    policy.WithOrigins("http://localhost:7890").WithHeaders("authorization")));

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // The signing keys are fetched from the provider's discovery document and cached.
        // The signature, issuer and expiry are checked on every request.
        options.Authority = "http://localhost:5200";
        // aud: only tokens meant for this API. This also turns away ID tokens, whose aud is the client.
        options.Audience = "api";
        // Only access tokens. Not every provider sets this type: Microsoft Entra sends "JWT".
        options.TokenValidationParameters.ValidTypes = ["at+jwt"];
        options.MapInboundClaims = false;
        options.TokenValidationParameters.NameClaimType = "sub";

        options.RequireHttpsMetadata = false;   // only for a local provider on plain HTTP
    });

// A valid token only says who is calling. Each endpoint still checks what they may do.
// "scope" is a space-separated list here; Microsoft Entra calls the claim "scp".
builder.Services.AddAuthorization(options => options.AddPolicy("orders", policy =>
    policy.RequireAssertion(context =>
        context.User.FindFirst("scope")?.Value.Split(' ').Contains("api") == true)));

var app = builder.Build();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

// "sub" says who the caller is. Return only what belongs to them.
app.MapGet("/orders", (HttpContext http) => new { owner = http.User.Identity!.Name, orders = Array.Empty<string>() })
    .RequireAuthorization("orders");

app.Run();
