using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using AevumLux.Core.Helpers;
using AevumLux.Core.Services.Interfaces;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace AevumLux.Views.FlowSimulator;

/// <summary>
/// A minimal popup window hosting a WebView2 control, used to drive the user through an
/// authorization_code flow's browser step. Watches outgoing navigations for one that starts
/// with the client's redirect URI, captures the full URL (including the code/state/error query
/// params the server appended), then closes itself. Also captures the login page's own POST
/// (username/password submission) as it happens, so Flow Simulator can show it as a real step —
/// not just the final redirect — instead of collapsing "open browser" and "user signs in" into
/// one invisible step.
/// </summary>
public sealed partial class AuthorizePopupWindow : Window
{
    private readonly string _redirectUri;
    private readonly TaskCompletionSource<Uri> _redirectCaptured = new();
    private readonly TaskCompletionSource<(string Method, string Url, string? Body)> _loginSubmissionCaptured = new();
    private AuthorizeRequestRejectedException? _rejection;

    public Task<Uri> RedirectCaptured => _redirectCaptured.Task;

    /// <summary>Raised when a page loads successfully, as opposed to a redirect straight back.</summary>
    public event Action? PageShown;

    /// <summary>Raised with the reason when a page could not be loaded at all, such as a server that is down.</summary>
    public event Action<string>? PageFailed;

    /// <summary>Raised with the HTTP status of the authorize request itself.</summary>
    public event Action<int>? AuthorizeResponded;

    /// <summary>
    /// Resolves with the login page's own POST (method, URL, form body) the moment the user
    /// submits it — separate from <see cref="RedirectCaptured"/>, which only resolves once the
    /// server redirects back to the client's redirect_uri afterward.
    /// </summary>
    public Task<(string Method, string Url, string? Body)> LoginSubmissionCaptured => _loginSubmissionCaptured.Task;

    public AuthorizePopupWindow(Uri authorizeUrl, string redirectUri)
    {
        _redirectUri = redirectUri;
        InitializeComponent();

        Title = "Sign in — AevumLux Flow Simulator";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(480, 640));

        Closed += (_, _) =>
        {
            // Closing the provider's error page is how the user finishes reading it.
            _redirectCaptured.TrySetException((Exception?)_rejection ?? new OperationCanceledException("The authorization popup was closed before completing."));
            _loginSubmissionCaptured.TrySetCanceled();
        };

        _ = InitializeBrowserAsync(authorizeUrl);
    }

    private async Task InitializeBrowserAsync(Uri authorizeUrl)
    {
        try
        {
            await Browser.EnsureCoreWebView2Async();
        }
        catch (Exception ex)
        {
            // Report it as a failed step; otherwise the window just stays blank.
            _redirectCaptured.TrySetException(new BrowserUnavailableException($"The embedded browser (WebView2) could not start: {ex.Message}", ex));
            Close();
            return;
        }

        // WebResourceRequested sees the raw outgoing request (including the POST body a form
        // submit sends) before it leaves the browser — NavigationStarting alone only exposes
        // the target URL, not what a form actually posted. Filtered on All (not just Document)
        // since a form POST's navigation isn't always classified as Document by WebView2, and
        // missing it here means the login step falls back to a placeholder instead of the real
        // captured request/credentials.
        var authorizePathPrefix = authorizeUrl.GetLeftPart(UriPartial.Path);
        Browser.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        Browser.CoreWebView2.WebResourceRequested += (_, args) =>
        {
            if (args.Request.Method == "POST"
                && args.Request.Uri.StartsWith(authorizePathPrefix, StringComparison.OrdinalIgnoreCase)
                && !_loginSubmissionCaptured.Task.IsCompleted)
            {
                string? body = null;
                if (args.Request.Content is IRandomAccessStream stream)
                {
                    // Read via a .NET Stream wrapper without disposing the underlying
                    // IRandomAccessStream, then seek it back to 0 so the real request still
                    // goes out to the server with its body intact.
                    using var netStream = stream.AsStreamForRead();
                    using var reader = new StreamReader(netStream, leaveOpen: true);
                    body = reader.ReadToEnd();
                    stream.Seek(0);
                }

                _loginSubmissionCaptured.TrySetResult((args.Request.Method, args.Request.Uri, body));
            }
        };

        Browser.CoreWebView2.NavigationStarting += (_, args) =>
        {
            if (MatchesRedirect(args.Uri, _redirectUri))
            {
                args.Cancel = true;
                _redirectCaptured.TrySetResult(new Uri(args.Uri));
                Close();
            }
        };

        // The server can reject the request outright (e.g. a redirect_uri mismatch) before it
        // ever gets to showing a login page or issuing a real OAuth redirect — in that case the
        // popup just displays the raw error JSON and neither NavigationStarting's redirect-URI
        // check nor the login-submission capture ever fires, leaving RedirectCaptured's task
        // pending forever (and Flow Simulator stuck showing stale data from a previous run).
        // Watching the top-level document's actual HTTP status on the very first request to the
        // authorize URL is what catches that case — a distinct exception type from "popup closed
        // early" or "redirect never came" so the service layer can tell this apart and report it
        // as a rejection of the initial GET, not a failed login step.
        //
        // Only the status code is read here (synchronously — args.Response is only valid for
        // the duration of this callback without taking a deferral, and the status code is all
        // this check needs). Setting the TCS result and closing the window are deferred to the
        // UI thread's next dispatch cycle via DispatcherQueue rather than done inline: closing
        // the Window — which tears down CoreWebView2 — from inside a WebResourceResponseReceived
        // callback while WebView2's native code is still actively processing that same response
        // is unsafe reentrancy and was observed to crash with AccessViolationException.
        var checkedFirstResponse = false;
        var dispatcherQueue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("No DispatcherQueue for the current thread — AuthorizePopupWindow must be constructed on a UI thread.");
        Browser.CoreWebView2.WebResourceResponseReceived += (sender, args) =>
        {
            // Prefix match, not exact equality — WebView2 can report the request URL with
            // different query-parameter encoding/ordering than authorizeUrl.ToString() even
            // though it's logically the same request, which would otherwise silently make this
            // check never fire for any response and leave RedirectCaptured pending forever.
            if (checkedFirstResponse
                || !args.Request.Uri.StartsWith(authorizePathPrefix, StringComparison.OrdinalIgnoreCase)
                || args.Request.Method != "GET"
                || _redirectCaptured.Task.IsCompleted)
            {
                return;
            }

            checkedFirstResponse = true;
            AuthorizeResponded?.Invoke(args.Response.StatusCode);
            if (args.Response.StatusCode < 400)
                return;

            _ = ReportRejectionAsync(args.Response, dispatcherQueue);
        };

        // A redirect to the redirect URI is cancelled above, so it never counts as a loaded page.
        Browser.CoreWebView2.NavigationCompleted += (_, args) =>
        {
            if (args.IsSuccess)
                PageShown?.Invoke();
            // Cancelling the navigation to the redirect URI also ends here, and is not a failure.
            else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled && !_redirectCaptured.Task.IsCompleted)
                PageFailed?.Invoke(args.WebErrorStatus.ToString());
        };

        Browser.CoreWebView2.Navigate(authorizeUrl.ToString());
    }

    /// <summary>
    /// True for the redirect URI itself, with or without a query or fragment. A longer path such as
    /// /callbackevil is somewhere else, and an empty redirect URI matches nothing.
    /// </summary>
    private static bool MatchesRedirect(string uri, string redirectUri)
    {
        if (string.IsNullOrWhiteSpace(redirectUri) || !uri.StartsWith(redirectUri, StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.Length == redirectUri.Length || redirectUri.EndsWith('/') || uri[redirectUri.Length] is '?' or '#' or '/';
    }

    /// <summary>Reads why the provider refused before the window, and the response with it, goes away.</summary>
    private async Task ReportRejectionAsync(CoreWebView2WebResourceResponseView response, DispatcherQueue dispatcherQueue)
    {
        var statusCode = response.StatusCode;
        var reading = ReadBodyAsync(response);
        var body = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(1.5))) == reading ? await reading : string.Empty;

        var rejection = new AuthorizeRequestRejectedException(statusCode, ErrorPageText.From(body));

        dispatcherQueue.TryEnqueue(() =>
        {
            // A web page is meant for the person signing in, so leave it up until they close it.
            if (body.TrimStart().StartsWith('<'))
            {
                _rejection = rejection;
                return;
            }

            _redirectCaptured.TrySetException(rejection);
            Close();
        });
    }

    private static async Task<string> ReadBodyAsync(CoreWebView2WebResourceResponseView response)
    {
        try
        {
            var content = await response.GetContentAsync();
            using var reader = new StreamReader(content.AsStreamForRead());
            return await reader.ReadToEndAsync();
        }
        catch (Exception)
        {
            // No readable body; the step still reports the status code.
            return string.Empty;
        }
    }
}
