using AevumLux.Views.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.FlowExplanations;

/// <summary>Builds Authorization Code + PKCE from an empty folder: identity server, API and client.</summary>
public sealed partial class AuthCodeGuide : UserControl
{
    public AuthCodeGuide()
    {
        InitializeComponent();
    }

    private void AppType_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Raised while the page is still being built, before the panels exist.
        if (Spa is null)
            return;

        var spa = sender.Items.IndexOf(sender.SelectedItem) == 1;
        Web.Visibility = spa ? Visibility.Collapsed : Visibility.Visible;
        Spa.Visibility = spa ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSimulator_Click(object sender, RoutedEventArgs e) =>
        ShellWindow.Instance?.OpenFlowSimulator("scenario-ac-happy-path");
}
