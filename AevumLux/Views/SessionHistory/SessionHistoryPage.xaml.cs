using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace AevumLux.Views.SessionHistory;

/// <summary>Code-behind for the Session History page. Only handles copying to the clipboard.</summary>
public sealed partial class SessionHistoryPage : Page
{
    public SessionHistoryViewModel ViewModel { get; }

    public SessionHistoryPage()
    {
        ViewModel = App.Services.GetRequiredService<SessionHistoryViewModel>();
        InitializeComponent();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string payload })
            return;

        var data = new DataPackage();
        data.SetText(payload);
        Clipboard.SetContent(data);
    }
}
