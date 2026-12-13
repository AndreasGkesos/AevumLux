using System.Net;
using Microsoft.AspNetCore.Antiforgery;

/// <summary>The one page of this app. It looks different for a person who is signed in.</summary>
public static class StartPage
{
    public static IResult Show(HttpContext http, IAntiforgery antiforgery)
    {
        string body;
        if (http.User.Identity?.IsAuthenticated == true)
        {
            var token = antiforgery.GetAndStoreTokens(http);
            body = $"""
                <p>Signed in as <b>{WebUtility.HtmlEncode(http.User.Identity.Name)}</b>
                   ({WebUtility.HtmlEncode(http.User.FindFirst("email")?.Value)},
                   email confirmed: {WebUtility.HtmlEncode(http.User.FindFirst("email_verified")?.Value)})</p>
                <p>Your id at the provider (sub): {WebUtility.HtmlEncode(http.User.FindFirst("sub")?.Value)}</p>
                <form method="post" action="/signout">
                  <input type="hidden" name="{token.FormFieldName}" value="{token.RequestToken}">
                  <button>Sign out</button>
                </form>
                """;
        }
        else
        {
            body = "<p><a href=\"/signup\">Create account</a> · <a href=\"/signin\">Sign in</a></p>";
        }

        return Results.Content($"""
            <!doctype html><meta charset="utf-8"><title>Sign-up sample</title>
            <body style="font-family: sans-serif; max-width: 520px; margin: 60px auto"><h1>Sign-up sample</h1>{body}</body>
            """, "text/html");
    }
}
