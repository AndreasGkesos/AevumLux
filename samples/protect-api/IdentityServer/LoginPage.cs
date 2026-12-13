using System.Net;
using Microsoft.AspNetCore.Antiforgery;

/// <summary>The only page the identity server shows. Your apps never see what is typed here.</summary>
public static class LoginPage
{
    public static IResult Show(AntiforgeryTokenSet antiforgery, string returnUrl, bool failed = false)
    {
        var error = failed ? "<p style='color:#a00'>Wrong username or password.</p>" : "";
        return Results.Content($"""
            <!doctype html>
            <meta charset="utf-8">
            <title>Sign in</title>
            <body style="font-family: sans-serif; max-width: 320px; margin: 60px auto">
              <h1>Sign in</h1>
              {error}
              <form method="post" action="/login">
                <input type="hidden" name="{antiforgery.FormFieldName}" value="{antiforgery.RequestToken}">
                <input type="hidden" name="returnUrl" value="{WebUtility.HtmlEncode(returnUrl)}">
                <p><label>Username<br><input name="username" autofocus></label></p>
                <p><label>Password<br><input name="password" type="password"></label></p>
                <button>Sign in</button>
              </form>
            </body>
            """, "text/html");
    }
}
