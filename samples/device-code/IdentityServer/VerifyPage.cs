using System.Net;
using Microsoft.AspNetCore.Antiforgery;

/// <summary>Where the person types the code shown on the device, then approves or refuses.</summary>
public static class VerifyPage
{
    public static IResult AskCode(AntiforgeryTokenSet antiforgery, bool failed = false)
    {
        var error = failed ? "<p style='color:#a00'>That code is wrong or has expired.</p>" : "";
        return Page($"""
            <h1>Connect a device</h1>
            {error}
            <form method="post" action="/connect/verify">
              {Hidden(antiforgery.FormFieldName, antiforgery.RequestToken!)}
              <p><label>Code shown on the device<br><input name="user_code" autofocus></label></p>
              <button>Continue</button>
            </form>
            """);
    }

    public static IResult Confirm(AntiforgeryTokenSet antiforgery, string userCode, string clientId, IEnumerable<string> scopes) =>
        Page($"""
            <h1>Allow this device?</h1>
            <p><b>{WebUtility.HtmlEncode(clientId)}</b> asks for: {WebUtility.HtmlEncode(string.Join(", ", scopes))}</p>
            <p>Code: <b>{WebUtility.HtmlEncode(userCode)}</b></p>
            <p>Only continue if you started this yourself and your device shows the same code.</p>
            <form method="post" action="/connect/verify">
              {Hidden(antiforgery.FormFieldName, antiforgery.RequestToken!)}
              {Hidden("user_code", userCode)}
              <button name="decision" value="approve">Allow</button>
              <button name="decision" value="deny">Refuse</button>
            </form>
            """);

    private static string Hidden(string name, string value) =>
        $"""<input type="hidden" name="{name}" value="{WebUtility.HtmlEncode(value)}">""";

    private static IResult Page(string body) => Results.Content($"""
        <!doctype html>
        <meta charset="utf-8">
        <title>Connect a device</title>
        <body style="font-family: sans-serif; max-width: 320px; margin: 60px auto">
        {body}
        </body>
        """, "text/html");
}
