using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.Settings;

/// <summary>Code-behind for the Settings page. Only asks before deleting the user's data.</summary>
public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    private async void DeleteData_Click(object sender, RoutedEventArgs e)
    {
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete all your data?",
            Content = $"This removes your saved providers, settings, logs and sign-in cookies in {App.DataFolder}, then closes AevumLux. It can't be undone.",
            PrimaryButtonText = "Delete and close",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        if (!await App.DeleteUserDataAsync())
        {
            var failed = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Some files are still in use",
                Content = $"Close AevumLux, then delete this folder by hand: {App.DataFolder}",
                CloseButtonText = "Close",
            };
            await failed.ShowAsync();
        }

        Application.Current.Exit();
    }
}
