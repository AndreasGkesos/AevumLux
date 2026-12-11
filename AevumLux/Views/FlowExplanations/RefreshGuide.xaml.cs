using AevumLux.Views.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.FlowExplanations;

/// <summary>Adds refresh tokens to the Authorization Code + PKCE projects.</summary>
public sealed partial class RefreshGuide : UserControl
{
    public RefreshGuide()
    {
        InitializeComponent();
    }

    private void AppType_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Raised while the page is still being built, before the panels exist.
        if (TypeScript is null)
            return;

        var typeScript = sender.Items.IndexOf(sender.SelectedItem) == 1;
        CSharp.Visibility = typeScript ? Visibility.Collapsed : Visibility.Visible;
        TypeScript.Visibility = typeScript ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSimulator_Click(object sender, RoutedEventArgs e) =>
        ShellWindow.Instance?.OpenFlowSimulator("scenario-ac-happy-path");
}
