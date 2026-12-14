using AevumLux.Core.Models;

namespace AevumLux.Core.Services.Interfaces;

/// <summary>
/// Drives the user through an authorization_code flow's browser step and captures the
/// redirect back to the client's redirect URI. Implemented in the app layer (WebView2 popup)
/// since Core has no UI framework dependency — the flow simulator service calls this to get
/// from "here is the authorize URL" to "here is the code/state/error that came back".
/// </summary>
public interface IAuthorizationRedirectHandler
{
    /// <summary>
    /// Navigates to <paramref name="authorizeUrl"/> and waits for the browser to be redirected
    /// to a URL starting with <paramref name="redirectUri"/>, then returns that full redirect URL.
    /// If <paramref name="onLoginSubmitted"/> is given, it's invoked as soon as the login page's
    /// own POST (username/password submission) is observed, with the raw method/URL/body of
    /// that request — separate from, and before, the eventual redirect.
    /// <paramref name="onPageShown"/> is invoked when a page actually loads in the browser; it stays
    /// uncalled when the server redirects straight back, for example with an existing session.
    /// <paramref name="onAuthorizeResponse"/> receives the HTTP status of the authorize request
    /// itself. <paramref name="onPageFailed"/> receives the reason when a page could not be loaded at all
    /// (provider down, wrong address). On an error status the browser may stay open showing the provider's error page,
    /// and the task then ends only when the user closes it.
    /// </summary>
    Task<Uri> CaptureRedirectAsync(
        Uri authorizeUrl,
        string redirectUri,
        Action<HttpRequestDetail>? onLoginSubmitted = null,
        Action? onPageShown = null,
        Action<int>? onAuthorizeResponse = null,
        Action<string>? onPageFailed = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens <paramref name="url"/> in a browser popup and waits for the user to close it —
    /// used for steps with no redirect_uri to capture (e.g. Device Code's verification page),
    /// where the point is just to make the user actually see and interact with a real page.
    /// </summary>
    Task ShowInteractivePageAsync(Uri url, CancellationToken cancellationToken = default);
}

/// <summary>
/// Thrown by <see cref="IAuthorizationRedirectHandler.CaptureRedirectAsync"/> when the server
/// rejects the very first request to the authorize endpoint outright (e.g. a redirect_uri
/// mismatch) — before any login page is shown or any real OAuth redirect happens. Distinct from
/// a generic capture failure (popup closed early, network issue) so the flow simulator can
/// report this as the initial authorize request itself failing, not a failed login step.
/// </summary>
public sealed class AuthorizeRequestRejectedException(int statusCode, string responseBody)
    : Exception($"The authorization server rejected the request outright (HTTP {statusCode}) before any login page or redirect.")
{
    public int StatusCode { get; } = statusCode;
    public string ResponseBody { get; } = responseBody;
}

/// <summary>
/// Thrown by <see cref="IAuthorizationRedirectHandler.CaptureRedirectAsync"/> when the browser itself
/// could not start (for WebView2, usually a missing or damaged runtime), so no page was ever shown.
/// </summary>
public sealed class BrowserUnavailableException(string message, Exception inner) : Exception(message, inner);
