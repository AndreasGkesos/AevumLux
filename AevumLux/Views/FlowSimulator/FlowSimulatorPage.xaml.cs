using AevumLux.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AevumLux.Views.FlowSimulator;

/// <summary>Code-behind for the Flow Simulator page. Switches between the setup tabs, opens a requested scenario and keeps the
/// page between visits.</summary>
public sealed partial class FlowSimulatorPage : Page
{
    public FlowSimulatorViewModel ViewModel { get; }

    public FlowSimulatorPage()
    {
        ViewModel = App.Services.GetRequiredService<FlowSimulatorViewModel>();
        InitializeComponent();
    }

    private bool _visited;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string scenarioId)
            _ = ViewModel.SelectScenarioAsync(scenarioId);
        else if (e.NavigationMode != NavigationMode.New || _visited)
            _ = ViewModel.ReloadProvidersAsync();
        _visited = true;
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
