using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>The pages a person uses: create an account, confirm the email, sign in.</summary>
public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this WebApplication app)
    {
        app.MapGet("/register", (HttpContext http, IAntiforgery antiforgery, string? returnUrl) =>
            Pages.Register(antiforgery.GetAndStoreTokens(http), IsLocalPath(returnUrl) ? returnUrl! : "/"));

        app.MapPost("/register", async (HttpContext http, IAntiforgery antiforgery, IDataProtectionProvider protection) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))   // stops another site from submitting this form
                return Results.BadRequest();

            var form = await http.Request.ReadFormAsync();
            var name = form["name"].ToString();
            var email = form["email"].ToString();
            var password = form["password"].ToString();
            var returnUrl = IsLocalPath(form["returnUrl"]) ? form["returnUrl"].ToString() : "/";

            var errors = Checks.Registration(name, email, password);
            if (errors.Count > 0)
                return Pages.Register(antiforgery.GetAndStoreTokens(http), returnUrl, name, email, errors);

            if (Users.Create(name, email, password) is { } user)
            {
                // A link only the owner of the mailbox can open, valid for a day. Without it, anyone could
                // sign up with someone else's address, or with one that does not exist.
                var token = protection.CreateProtector("email-confirmation").ToTimeLimitedDataProtector()
                    .Protect(user.Id, TimeSpan.FromHours(24));
                var link = $"http://localhost:5200/confirm?token={Uri.EscapeDataString(token)}&returnUrl={Uri.EscapeDataString(returnUrl)}";
                Mail.Send(user.Email, "Confirm your email", $"Hello {user.Name},\n\nOpen this link to finish creating your account:\n{link}\n\nIf you didn't ask for this, ignore this message.");
            }
            else
            {
                // The address already has an account. Say so only to its owner, by email: the page below is
                // the same either way, so it can't be used to find out who has an account here.
                Mail.Send(Users.Normalize(email), "You already have an account",
                    "Someone tried to create an account with this address, but you already have one.\n\nIf it was you, sign in at http://localhost:5200/login. If you forgot the password, use the reset link there.");
            }

            return Pages.CheckEmail(email.Trim());
        }).RequireRateLimiting("accounts");

        // The link in the email only shows a button. The POST below does the confirming.
        app.MapGet("/confirm", (string? token, string? returnUrl) =>
            Pages.ConfirmEmail(token ?? "", IsLocalPath(returnUrl) ? returnUrl! : "/"));

        app.MapPost("/confirm", async (HttpContext http, IDataProtectionProvider protection) =>
        {
            var form = await http.Request.ReadFormAsync();
            var returnUrl = form["returnUrl"].ToString();

            string id;
            try
            {
                id = protection.CreateProtector("email-confirmation").ToTimeLimitedDataProtector().Unprotect(form["token"].ToString());
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                return Results.Content("This link is wrong or has expired. Create the account again.", "text/plain");
            }

            if (Users.FindById(id) is not { } user)
                return Results.Content("This link is wrong or has expired. Create the account again.", "text/plain");

            user.EmailConfirmed = true;

            return Results.Redirect("/login?confirmed=1&returnUrl=" + Uri.EscapeDataString(IsLocalPath(returnUrl) ? returnUrl : "/"));
        });

        app.MapGet("/login", (HttpContext http, IAntiforgery antiforgery, string? returnUrl, string? confirmed) =>
            Pages.Login(antiforgery.GetAndStoreTokens(http), IsLocalPath(returnUrl) ? returnUrl! : "/",
                message: confirmed is null ? null : "Your email is confirmed. Sign in to continue."));

        app.MapPost("/login", async (HttpContext http, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))
                return Results.BadRequest();

            var form = await http.Request.ReadFormAsync();
            var email = form["email"].ToString();
            var returnUrl = IsLocalPath(form["returnUrl"]) ? form["returnUrl"].ToString() : "/";

            // The same answer for "no such account" and "wrong password".
            if (Users.Check(email, form["password"].ToString()) is not { } user)
                return Pages.Login(antiforgery.GetAndStoreTokens(http), returnUrl, email, "Wrong email or password.", failed: true);

            // Only said once the password was right, so it tells a stranger nothing.
            if (!user.EmailConfirmed)
                return Pages.Login(antiforgery.GetAndStoreTokens(http), returnUrl, email, "Confirm your email first: open the link we sent you.", failed: true);

            var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
            identity.AddClaim(new Claim(Claims.Subject, user.Id));
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            // Only ever back to a page of this server, never to an address someone slipped into the link.
            return Results.LocalRedirect(returnUrl);
        }).RequireRateLimiting("accounts");

        // Development only: where the emails this example "sends" can be read. Remove it once you send real ones.
        app.MapGet("/dev/outbox", Pages.Outbox);
    }

    // A local path starts with one slash. Empty, "//host" and full addresses would make LocalRedirect throw.
    static bool IsLocalPath(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
}
