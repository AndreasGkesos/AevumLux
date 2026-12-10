using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace AevumLux.Views.TokenValidator;

/// <summary>Code-behind for the Token Validator page. Switches between the result tabs and copies the key set.</summary>
public sealed partial class TokenValidatorPage : Page
{
    public TokenValidatorViewModel ViewModel { get; }

    public TokenValidatorPage()
    {
        ViewModel = App.Services.GetRequiredService<TokenValidatorViewModel>();
        InitializeComponent();
    }

    private void Validate_Click(object sender, RoutedEventArgs e) => ResultTabs.SelectedIndex = 0;

    private void ResultTabs_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.IsKeysTabOpen = ResultTabs.SelectedIndex == 1;

    private void KeyInput_LostFocus(object sender, RoutedEventArgs e) => ViewModel.LoadKeysIfOpen();

    private void CopyJwks_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.Explorer.RawJson)) return;

        var data = new DataPackage();
        data.SetText(ViewModel.Explorer.RawJson);
        Clipboard.SetContent(data);
    }
}
