using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.FlowExplanations;

/// <summary>Sign-up and sign-out: what to get right, and an identity server, web app and single-page app that do it.</summary>
public sealed partial class SignUpGuide : UserControl
{
    public SignUpGuide()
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
}
