using System.Net;
using Microsoft.AspNetCore.Antiforgery;

/// <summary>The pages the identity server shows. Your apps never see what is typed here.</summary>
public static class Pages
{
    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");

    private static IResult Page(string title, string body, int status = 200) => Results.Content($"""
        <!doctype html>
        <meta charset="utf-8">
        <title>{title}</title>
        <body style="font-family: sans-serif; max-width: 360px; margin: 60px auto">
          <h1>{title}</h1>
          {body}
        </body>
        """, "text/html", statusCode: status);

    private static string Field(string label, string name, string value, Dictionary<string, string>? errors, string type = "text", string extra = "")
    {
        var error = errors is not null && errors.TryGetValue(name, out var message)
            ? $"<br><small style='color:#a00'>{H(message)}</small>" : "";
        return $"<p><label>{label}<br><input name='{name}' type='{type}' value='{H(value)}' style='width:100%' {extra}></label>{error}</p>";
    }

    public static IResult Register(AntiforgeryTokenSet token, string returnUrl,
        string name = "", string email = "", Dictionary<string, string>? errors = null) => Page("Create account", $"""
        <form method="post" action="/register">
          <input type="hidden" name="{token.FormFieldName}" value="{token.RequestToken}">
          <input type="hidden" name="returnUrl" value="{H(returnUrl)}">
          {Field("Name", "name", name, errors, extra: "autofocus autocomplete='name'")}
          {Field("Email", "email", email, errors, "email", "autocomplete='email'")}
          {Field("Password", "password", "", errors, "password", "id='password' autocomplete='new-password'")}
          <p><label><input type="checkbox" onclick="password.type = this.checked ? 'text' : 'password'"> Show password</label></p>
          <button>Create account</button>
        </form>
        <p>Already have an account? <a href="/login?returnUrl={Uri.EscapeDataString(returnUrl)}">Sign in</a></p>
        """, errors is { Count: > 0 } ? 400 : 200);

    // The same page whether the email was new or not, so it can't be used to find out who has an account.
    public static IResult CheckEmail(string email) => Page("Check your email", $"""
        <p>If {H(email)} can be used for a new account, we have sent a link to it. Open the link to finish.</p>
        <p><small>This example sends no real email. Open <a href="/dev/outbox">the outbox</a> to read it.</small></p>
        """);

    public static IResult Login(AntiforgeryTokenSet token, string returnUrl, string email = "", string? message = null, bool failed = false)
    {
        var note = failed ? $"<p style='color:#a00'>{H(message)}</p>" : message is null ? "" : $"<p style='color:#060'>{H(message)}</p>";
        return Page("Sign in", $"""
            {note}
            <form method="post" action="/login">
              <input type="hidden" name="{token.FormFieldName}" value="{token.RequestToken}">
              <input type="hidden" name="returnUrl" value="{H(returnUrl)}">
              {Field("Email", "email", email, null, "email", "autofocus autocomplete='username'")}
              {Field("Password", "password", "", null, "password", "autocomplete='current-password'")}
              <button>Sign in</button>
            </form>
            <p>No account yet? <a href="/register?returnUrl={Uri.EscapeDataString(returnUrl)}">Create one</a></p>
            """);
    }

    // Opening the confirmation link only shows this page. The account is confirmed by the button, a POST:
    // a mail scanner that opens every link in an email then can't confirm anything by itself.
    public static IResult ConfirmEmail(string token, string returnUrl) => Page("Confirm your email", $"""
        <form method="post" action="/confirm">
          <input type="hidden" name="token" value="{H(token)}">
          <input type="hidden" name="returnUrl" value="{H(returnUrl)}">
          <p>One more click to finish creating your account.</p>
          <button>Confirm</button>
        </form>
        """);

    // Shown when a sign-out request arrives without an id_token_hint: nothing proves the person asked for it.
    public static IResult ConfirmSignOut(AntiforgeryTokenSet token, IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> original) => Page("Sign out?", $"""
        <form method="post" action="/connect/logout">
          <input type="hidden" name="{token.FormFieldName}" value="{token.RequestToken}">
          {string.Concat(original.Select(p => $"<input type='hidden' name='{H(p.Key)}' value='{H(p.Value.ToString())}'>"))}
          <p>Do you want to sign out?</p>
          <button>Sign out</button>
        </form>
        """);

    public static IResult Outbox()
    {
        List<Mail.Message> sent;
        lock (Mail.Sent)
            sent = [.. Mail.Sent];
        var items = sent.Count == 0
            ? "<p>Nothing sent yet.</p>"
            : string.Concat(sent.Select(m => $"<hr><p><b>{H(m.Subject)}</b><br>To: {H(m.To)}<br>{H(m.At.ToString("T"))}</p><p style='white-space:pre-wrap;word-break:break-all'>{AsLinks(m.Body)}</p>"));
        return Page("Outbox", $"<p><i>Development only: a real server sends these as email.</i></p>{items}");
    }

    private static string AsLinks(string body) => System.Text.RegularExpressions.Regex.Replace(
        H(body), @"https?://\S+", match => $"<a href=\"{match.Value}\">{match.Value}</a>");

    public static IResult Home() => Page("Sample identity server", "<p>Apps sign people in here. <a href=\"/register\">Create an account</a></p>");
}
