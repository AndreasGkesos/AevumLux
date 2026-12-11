using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;

namespace AevumLux.Views.FlowSimulator;

/// <summary>
/// A minimal popup window hosting a WebView2 control, used for steps that need the user to
/// see and interact with a real page but have no redirect_uri to capture — e.g. Device Code's
/// verification page. Watches for the verification GET (the one carrying user_code, issued
/// after the login form's POST redirects to it) succeeding with a 200, and closes itself the
/// moment that happens — otherwise the window just sits there indefinitely after a successful
/// sign-in, since /connect/verify's success response is an empty 200 with nothing else to
/// navigate to or watch for. The caller awaits <see cref="Window.Closed"/>; there is no result
/// to extract here, unlike <see cref="AuthorizePopupWindow"/>.
/// </summary>
public sealed partial class InteractivePageWindow : Window
{
    public InteractivePageWindow(Uri url)
    {
        InitializeComponent();

        Title = "AevumLux Flow Simulator";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(480, 640));

        _ = InitializeBrowserAsync(url);
    }

    private async Task InitializeBrowserAsync(Uri url)
    {
        await Browser.EnsureCoreWebView2Async();

        var verificationPath = url.GetLeftPart(UriPartial.Path);
        var dispatcherQueue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("No DispatcherQueue for the current thread — InteractivePageWindow must be constructed on a UI thread.");

        Browser.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        Browser.CoreWebView2.WebResourceResponseReceived += (_, args) =>
        {
            // The test server's approval screen posts back with decision=allow or decision=deny in
            // the address. Everything before that (the sign-in, the code, the approval screen
            // itself) is the person still working. After Allow a 200 means the code was approved;
            // after Cancel the person is finished whatever page the server shows.
            var uri = args.Request.Uri;
            if (!uri.StartsWith(verificationPath, StringComparison.OrdinalIgnoreCase)
                || !uri.Contains("decision=", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var denied = uri.Contains("decision=deny", StringComparison.OrdinalIgnoreCase);
            if (args.Response.StatusCode != 200 && !denied)
                return;

            // Deferred to the UI thread's next dispatch cycle, same reasoning as
            // AuthorizePopupWindow: closing the Window (tearing down CoreWebView2) from inside
            // a WebResourceResponseReceived callback while WebView2 is still processing that
            // same response is unsafe reentrancy.
            dispatcherQueue.TryEnqueue(Close);
        };

        Browser.CoreWebView2.Navigate(url.ToString());
    }
}
