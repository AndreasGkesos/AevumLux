using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AevumLux.Views.FlowSimulator;

/// <summary>Code-behind for the Flow Simulator page. Only switches between the setup tabs.</summary>
public sealed partial class FlowSimulatorPage : Page
{
    public FlowSimulatorViewModel ViewModel { get; }

    public FlowSimulatorPage()
    {
        ViewModel = App.Services.GetRequiredService<FlowSimulatorViewModel>();
        InitializeComponent();
    }

    private void SetupTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Raised once while the page is still loading, before the panels exist.
        if (ConnectionTab is null || ExtraTab is null) return;

        var extra = sender.SelectedItem == ExtraTabItem;
        ConnectionTab.Visibility = extra ? Visibility.Collapsed : Visibility.Visible;
        ExtraTab.Visibility = extra ? Visibility.Visible : Visibility.Collapsed;
    }
}
