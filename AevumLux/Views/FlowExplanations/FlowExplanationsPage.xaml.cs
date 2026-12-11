using AevumLux.Views.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.FlowExplanations;

/// <summary>
/// Which flow to use, and a guide per flow for building it. The content never changes at runtime,
/// so there is no ViewModel.
/// </summary>
public sealed partial class FlowExplanationsPage : Page
{
    public FlowExplanationsPage()
    {
        InitializeComponent();
    }

    // A fixed width, so every tab sits in the same centred column. With only a MaxWidth, a tab whose
    // content is narrower than the column is placed off-centre.
    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Column.Width = Math.Max(0, Math.Min(1100, e.NewSize.Width - Scroller.Padding.Left - Scroller.Padding.Right));

    private void OpenSimulator_Click(object sender, RoutedEventArgs e) =>
        ShellWindow.Instance?.OpenFlowSimulator((string)((FrameworkElement)sender).Tag);

    private void Flow_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Raised while the page is still being built, before the tabs exist.
        if (PasswordTab is null)
            return;

        FrameworkElement[] tabs = [StartTab, TermsTab, ClientCredentialsTab, AuthCodeTab, RefreshTab, DeviceTab, ImplicitTab, PasswordTab];
        var selected = sender.Items.IndexOf(sender.SelectedItem);
        for (var i = 0; i < tabs.Length; i++)
            tabs[i].Visibility = i == selected ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
    }
}
