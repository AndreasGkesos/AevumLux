using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace AevumLux.Views.FlowSimulator;

/// <summary>
/// A minimal popup window hosting a WebView2 control, used for steps that need the user to
/// see and interact with a real page but have no redirect_uri to capture — e.g. Device Code's
/// verification page. Watches for the approval form's POST (decision=allow or decision=deny) and
/// closes itself once the person has decided — an approved code answers with an empty 200 and
/// there is nothing else to navigate to, so otherwise the window would sit there indefinitely. The caller awaits <see cref="Window.Closed"/>; there is no result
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

        // The test server's approval screen posts a form with decision=allow or decision=deny.
        // Everything before that (the sign-in, the code, the approval screen itself) is the person
        // still working, so the form's body is read as it leaves the browser.
        string? decision = null;
        Browser.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        Browser.CoreWebView2.WebResourceRequested += (_, args) =>
        {
            if (args.Request.Method != "POST"
                || !args.Request.Uri.StartsWith(verificationPath, StringComparison.OrdinalIgnoreCase)
                || args.Request.Content is not IRandomAccessStream stream)
            {
                return;
            }

            // Read through a wrapper without disposing the stream, then rewind it so the request still goes out intact.
            using var netStream = stream.AsStreamForRead();
            using var reader = new StreamReader(netStream, leaveOpen: true);
            var body = reader.ReadToEnd();
            stream.Seek(0);

            decision = body.Contains("decision=deny", StringComparison.OrdinalIgnoreCase) ? "deny"
                : body.Contains("decision=allow", StringComparison.OrdinalIgnoreCase) ? "allow"
                : null;
        };

        Browser.CoreWebView2.WebResourceResponseReceived += (_, args) =>
        {
            // After Allow a 200 means the code was approved; after Cancel the person is finished
            // whatever page the server shows.
            if (decision is null
                || args.Request.Method != "POST"
                || !args.Request.Uri.StartsWith(verificationPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var denied = decision == "deny";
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
