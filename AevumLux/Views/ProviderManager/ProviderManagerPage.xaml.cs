using AevumLux.Core.Models;
using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.ProviderManager;

/// <summary>Code-behind for the Provider Manager page. Only hosts the delete confirmation dialog.</summary>
public sealed partial class ProviderManagerPage : Page
{
    public ProviderManagerViewModel ViewModel { get; }

    public ProviderManagerPage()
    {
        ViewModel = App.Services.GetRequiredService<ProviderManagerViewModel>();
        InitializeComponent();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OidcProvider provider })
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete provider?",
            Content = $"'{provider.Name}' ({provider.IssuerUrl}) and its stored client secret will be permanently deleted. This can't be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.DeleteCommand.ExecuteAsync(provider);
    }
}
