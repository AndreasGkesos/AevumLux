using AevumLux.Views.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.FlowExplanations;

/// <summary>The terminology and the guides that are not flows: scopes and APIs, sign-up and sign-out, protecting an API.</summary>
public sealed partial class GuidesPage : Page
{
    public GuidesPage()
    {
        InitializeComponent();
    }

    // A fixed width, so every tab sits in the same centred column. With only a MaxWidth, a tab whose
    // content is narrower than the column is placed off-centre.
    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Column.Width = Math.Max(0, Math.Min(1100, e.NewSize.Width - Scroller.Padding.Left - Scroller.Padding.Right));

    private void OpenSimulator_Click(object sender, RoutedEventArgs e) =>
        ShellWindow.Instance?.OpenFlowSimulator((string)((FrameworkElement)sender).Tag);

    private void Guide_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Raised while the page is still being built, before the tabs exist.
        if (ProtectApiTab is null)
            return;

        FrameworkElement[] tabs = [StartTab, TermsTab, ScopesTab, SignUpTab, ProtectApiTab];
        var selected = sender.Items.IndexOf(sender.SelectedItem);
        for (var i = 0; i < tabs.Length; i++)
            tabs[i].Visibility = i == selected ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
    }
}
