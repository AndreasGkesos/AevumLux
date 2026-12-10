using System.Net;

namespace AevumLux.TestIdentityServer;

/// <summary>
/// The page a provider shows when it refuses a sign-in and can't safely redirect back to the app,
/// as with an unregistered redirect_uri. Used by scenarios that set showErrorPage.
/// </summary>
public static class ErrorPage
{
    public static string Render(string error, string description, string redirectUri) => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
            <meta charset="utf-8">
            <title>Sign-in error</title>
            <style>
                body { font-family: 'Segoe UI', sans-serif; background: #f3f3f3; margin: 0; padding: 32px; color: #1b1b1b; }
                main { background: #fff; border-radius: 8px; border-top: 4px solid #c42b1c; padding: 24px; box-shadow: 0 2px 8px rgba(0,0,0,.08); }
                h1 { font-size: 20px; margin: 0 0 12px; }
                p { line-height: 1.5; }
                code { background: #f3f3f3; padding: 2px 6px; border-radius: 4px; word-break: break-all; }
                small { color: #666; }
            </style>
        </head>
        <body>
            <main>
                <h1>We couldn't sign you in</h1>
                <p><code>{{WebUtility.HtmlEncode(error)}}</code></p>
                <p>{{WebUtility.HtmlEncode(description)}}</p>
                <p>The app sent this redirect_uri: <code>{{WebUtility.HtmlEncode(redirectUri)}}</code></p>
                <p><small>AevumLux Test IdP. Close this window to return to the app.</small></p>
            </main>
        </body>
        </html>
        """;
}
