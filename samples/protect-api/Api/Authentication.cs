using Microsoft.AspNetCore.Authentication.JwtBearer;

/// <summary>1. Who is calling? What the API checks about every token it receives.</summary>
public static class AuthenticationSetup
{
    public static void AddTokenAuthentication(this WebApplicationBuilder builder)
    {
        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                // The signing keys are fetched from the provider's discovery document and cached.
                // The signature, issuer and expiry are checked on every request.
                options.Authority = "http://localhost:5200";
                // aud: only tokens meant for this API. This also turns away ID tokens, whose aud is the client.
                options.Audience = "orders-api";
                // Only access tokens. Not every provider sets this type: Microsoft Entra sends "JWT".
                options.TokenValidationParameters.ValidTypes = ["at+jwt"];
                // The default allows tokens to be accepted five minutes after they expire.
                options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);

                // Keep claim names as the provider sends them ("sub", "role"), not renamed by Microsoft's mapping.
                options.MapInboundClaims = false;
                // These two decide what User.Identity.Name and User.IsInRole / [Authorize(Roles = ...)] look at.
                options.TokenValidationParameters.NameClaimType = "sub";
                options.TokenValidationParameters.RoleClaimType = "role";   // Microsoft Entra sends "roles"

                options.RequireHttpsMetadata = false;   // only for a local provider on plain HTTP
            });
    }
}
