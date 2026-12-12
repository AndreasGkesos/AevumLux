using System.Net;
using System.Text;

namespace AevumLux.TestIdentityServer;

/// <summary>
/// The approval screen of the device flow: after the person has typed the code and signed in, the
/// provider asks whether to let that device in. Allow and Cancel both post back to /connect/verify.
/// </summary>
internal static class ConsentPage
{
    public static string Render(string userCode, string deviceName, IEnumerable<string> scopes, string antiforgeryToken)
    {
        var code = WebUtility.HtmlEncode(userCode);
        var scopeList = new StringBuilder();
        foreach (var scope in scopes)
            scopeList.Append($"<li>{WebUtility.HtmlEncode(scope)}</li>");

        var action = WebUtility.HtmlEncode($"/connect/verify?user_code={Uri.EscapeDataString(userCode)}");

        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
                <meta charset="utf-8" />
                <title>Allow this device? — AevumLux Test IdentityServer</title>
                <style>
                    body { font-family: 'Segoe UI', sans-serif; background: #f3f3f3; display: flex; align-items: center; justify-content: center; height: 100vh; margin: 0; }
                    .card { background: white; border-radius: 8px; padding: 32px; width: 320px; box-shadow: 0 2px 8px rgba(0,0,0,0.12); }
                    h1 { font-size: 18px; margin: 0 0 12px; }
                    p { font-size: 14px; margin: 0 0 12px; color: #333; }
                    ul { margin: 0 0 16px; padding-left: 20px; font-size: 14px; }
                    .code { font-family: Consolas, monospace; background: #f0f0f0; padding: 2px 6px; border-radius: 4px; }
                    button { width: 100%; margin-top: 8px; padding: 10px; border: none; border-radius: 4px; font-size: 14px; cursor: pointer; }
                    button.allow { background: #0067c0; color: white; }
                    button.allow:hover { background: #005aa8; }
                    button.cancel { background: #e6e6e6; color: #222; }
                    button.cancel:hover { background: #d6d6d6; }
                </style>
            </head>
            <body>
                <div class="card">
                    <h1>Allow this device?</h1>
                    <p>Code <span class="code">{{code}}</span></p>
                    <p><strong>{{WebUtility.HtmlEncode(deviceName)}}</strong> wants to sign in as <strong>Test User</strong> and will be able to:</p>
                    <ul>{{scopeList}}</ul>
                    <form method="post" action="{{action}}">
                        <input type="hidden" name="user_code" value="{{code}}" />
                        <input type="hidden" name="__RequestVerificationToken" value="{{WebUtility.HtmlEncode(antiforgeryToken)}}" />
                        <button class="allow" type="submit" name="decision" value="allow">Allow</button>
                        <button class="cancel" type="submit" name="decision" value="deny">Cancel</button>
                    </form>
                </div>
            </body>
            </html>
            """;
    }
}
