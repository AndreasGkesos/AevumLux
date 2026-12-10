using AevumLux.Core.Services.Interfaces;
using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.TokenActions;

/// <summary>Code-behind for the Token Actions page: button clicks and the revoke confirmation.</summary>
public sealed partial class TokenActionsPage : Page
{
    public TokenActionsViewModel ViewModel { get; }

    public TokenActionsPage()
    {
        ViewModel = App.Services.GetRequiredService<TokenActionsViewModel>();
        InitializeComponent();
    }

    private async void UserInfo_Click(object sender, RoutedEventArgs e) => await ViewModel.RunAsync(TokenAction.UserInfo);

    private async void Introspect_Click(object sender, RoutedEventArgs e) => await ViewModel.RunAsync(TokenAction.Introspect);

    private async void Revoke_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Revoke this token?",
            Content = $"This asks {ViewModel.IssuerUrl} to cancel the token. Against a real provider it ends a real session and cannot be undone.",
            PrimaryButtonText = "Revoke",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.RunAsync(TokenAction.Revoke);
    }
}
