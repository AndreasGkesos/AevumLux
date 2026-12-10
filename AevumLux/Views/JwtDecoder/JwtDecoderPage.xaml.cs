using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace AevumLux.Views.JwtDecoder;

/// <summary>Code-behind for the JWT Decoder page. Only handles copying to the clipboard.</summary>
public sealed partial class JwtDecoderPage : Page
{
    public JwtDecoderViewModel ViewModel { get; }

    public JwtDecoderPage()
    {
        ViewModel = App.Services.GetRequiredService<JwtDecoderViewModel>();
        InitializeComponent();
    }

    private void CopyRawJson_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.RawJson)) return;

        var data = new DataPackage();
        data.SetText(ViewModel.RawJson);
        Clipboard.SetContent(data);
    }
}
