using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

/// <summary>
/// How the app signs people in: its own cookie session, and the identity server through OpenID Connect.
/// The addresses, client id, secret and scopes are the settings you change for your own provider.
/// </summary>
public static class LoginSetup
{
    public static void AddLogin(this WebApplicationBuilder builder)
    {
        builder.Services
            .AddAuthentication(options =>
            {
                // Your own session is a cookie. The provider is only asked when there is none.
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(options => options.Cookie.Name = "Register.WebApp")   // not the server's cookie name
            .AddOpenIdConnect(options =>
            {
                options.Authority = "http://localhost:5200";   // your provider's issuer URL
                options.ClientId = "my-web";
                // Keep a real secret out of source control: dotnet user-secrets init, then dotnet user-secrets set Oidc:ClientSecret <value>
                options.ClientSecret = builder.Configuration["Oidc:ClientSecret"] ?? "my-web-secret";
                options.CallbackPath = "/callback";            // must match the registered redirect URI
                // Where the provider sends the browser after signing out. Must be registered too.
                options.SignedOutCallbackPath = "/signout-callback-oidc";

                options.ResponseType = OpenIdConnectResponseType.Code;
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.UsePkce = true;

                options.Scope.Clear();
                options.Scope.Add("openid");   // who signed in
                options.Scope.Add("profile");  // their name
                options.Scope.Add("email");    // their email address

                // The ID token is kept in the session so that signing out can send it back as id_token_hint,
                // which tells the provider which session to end.
                options.SaveTokens = true;
                options.MapInboundClaims = false;     // keep claim names as the provider sends them
                options.TokenValidationParameters.NameClaimType = "name";

                // Only for local development on plain HTTP. Leave these out in production.
                options.RequireHttpsMetadata = false;
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

                // "Create account" asks the provider to start on its sign-up page. screen_hint is not part of
                // the standard; providers such as Auth0 use it, and one that doesn't know it ignores it.
                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    if (context.Properties.Items.TryGetValue("screen_hint", out var hint) && hint is not null)
                        context.ProtocolMessage.SetParameter("screen_hint", hint);
                    return Task.CompletedTask;
                };

                // The provider redirected back with an error, or the code could not be exchanged.
                options.Events.OnRemoteFailure = context =>
                {
                    var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
                    logger.LogWarning(context.Failure, "Sign-in failed");
                    context.Response.Redirect("/");   // back to the start page, where the person can try again
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            });
    }
}
