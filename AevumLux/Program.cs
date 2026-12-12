using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace AevumLux;

/// <summary>
/// The app's entry point, written out so a second copy can hand over to the first instead of
/// opening beside it and fighting over the database file.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var instance = AppInstance.FindOrRegisterForKey("AevumLux-main");
        if (!instance.IsCurrent)
        {
            // Another copy is running: tell it to come to the front, then leave.
            var arguments = AppInstance.GetCurrent().GetActivatedEventArgs();
            using var done = new ManualResetEventSlim();
            Task.Run(async () =>
            {
                try { await instance.RedirectActivationToAsync(arguments); }
                finally { done.Set(); }
            });
            done.Wait(TimeSpan.FromSeconds(10));
            return 0;
        }

        instance.Activated += (_, _) => App.BringToFront();

        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }
}
