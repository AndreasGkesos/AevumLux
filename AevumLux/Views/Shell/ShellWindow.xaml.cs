using AevumLux.Core.Services.Interfaces;
using AevumLux.Views.Discovery;
using AevumLux.Views.JwtDecoder;
using AevumLux.Views.TokenActions;
using AevumLux.Views.TokenValidator;
using AevumLux.Views.FlowSimulator;
using AevumLux.Views.FlowExplanations;
using AevumLux.Views.TokenDiff;
using AevumLux.Views.ProviderManager;
using AevumLux.Views.SessionHistory;
using AevumLux.Views.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AevumLux.Views.Shell;

/// <summary>
/// The root window containing the NavigationView shell.
/// Code-behind is strictly limited to navigation routing and Mica backdrop setup.
/// </summary>
public sealed partial class ShellWindow : Window
{
    private readonly Dictionary<string, Type> _pageMap = new()
    {
        ["Discovery"] = typeof(DiscoveryPage),
        ["JwtDecoder"] = typeof(JwtDecoderPage),
        ["TokenValidator"] = typeof(TokenValidatorPage),
        ["TokenActions"] = typeof(TokenActionsPage),
        ["FlowSimulator"] = typeof(FlowSimulatorPage),
        ["FlowGuides"] = typeof(FlowGuidesPage),
        ["Guides"] = typeof(GuidesPage),
        ["TokenDiff"] = typeof(TokenDiffPage),
        ["ProviderManager"] = typeof(ProviderManagerPage),
        ["SessionHistory"] = typeof(SessionHistoryPage),
        ["Settings"] = typeof(SettingsPage)
    };

    private readonly IAppSettingsService _appSettings = App.Services.GetRequiredService<IAppSettingsService>();
    private NavigationViewItem? _flowGuidesItem;
    private NavigationViewItem? _guidesItem;

    /// <summary>The app's window, for a page that needs to send the user to another one.</summary>
    public static ShellWindow? Instance { get; private set; }

    private string? _scenarioToOpen;

    /// <summary>Goes to Flow Simulator with a test scenario already selected.</summary>
    public void OpenFlowSimulator(string scenarioId)
    {
        _scenarioToOpen = scenarioId;
        NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == "FlowSimulator");
    }

    public ShellWindow()
    {
        Instance = this;
        InitializeComponent();
        TrySetMicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetWindowIcon();
        _appSettings.ShowFlowExplanationsChanged += (_, show) => RefreshFlowExplanationsVisibility(show);
        ApplyTheme(_appSettings.Theme);
        _appSettings.ThemeChanged += (_, theme) => ApplyTheme(theme);
        // Windows changing its own theme matters when the app follows it.
        RootGrid.ActualThemeChanged += (_, _) => ColourCaptionButtons();
    }

    private void ApplyTheme(AppTheme theme)
    {
        RootGrid.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        ColourCaptionButtons();
    }

    /// <summary>
    /// The minimize/maximize/close buttons are drawn by Windows and follow the Windows theme, not the
    /// theme of the window's content, so they are coloured here to stay readable on the page behind them.
    /// </summary>
    private void ColourCaptionButtons()
    {
        var titleBar = AppWindow.TitleBar;
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        var foreground = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var hover = dark ? Windows.UI.Color.FromArgb(32, 255, 255, 255) : Windows.UI.Color.FromArgb(24, 0, 0, 0);

        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonPressedBackgroundColor = hover;
        titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(128, foreground.R, foreground.G, foreground.B);
    }

    private void SetWindowIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);
    }

    private void NavView_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshFlowExplanationsVisibility(_appSettings.ShowFlowExplanations);
        NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>().First();
        NavigateTo("Discovery");
    }

    /// <summary>Adds or removes the Flow Guides and Concepts &amp; Guides nav items to match the current setting.</summary>
    private void RefreshFlowExplanationsVisibility(bool show)
    {
        if (show)
        {
            if (_flowGuidesItem is null)
            {
                _flowGuidesItem = new NavigationViewItem
                {
                    Tag = "FlowGuides",
                    Content = "Flow Guides",
                    Icon = new FontIcon { Glyph = "\uE82D" }
                };
                ToolTipService.SetToolTip(_flowGuidesItem, "How each OAuth 2.0 / OIDC flow works, and how to build it yourself");
                NavView.MenuItems.Add(_flowGuidesItem);
            }

            if (_guidesItem is null)
            {
                _guidesItem = new NavigationViewItem
                {
                    Tag = "Guides",
                    Content = "Concepts & Guides",
                    Icon = new FontIcon { Glyph = "\uE8F1" }
                };
                ToolTipService.SetToolTip(_guidesItem, "Terms, scopes and APIs, sign-up and sign-out, protecting an API");
                NavView.MenuItems.Add(_guidesItem);
            }
        }
        else
        {
            if (_flowGuidesItem is not null)
            {
                NavView.MenuItems.Remove(_flowGuidesItem);
                _flowGuidesItem = null;
            }

            if (_guidesItem is not null)
            {
                NavView.MenuItems.Remove(_guidesItem);
                _guidesItem = null;
            }
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
            NavigateTo(tag);
    }

    private void NavigateTo(string tag)
    {
        if (!_pageMap.TryGetValue(tag, out var pageType))
            return;

        ContentFrame.Navigate(pageType, pageType == typeof(FlowSimulatorPage) ? _scenarioToOpen : null);
        _scenarioToOpen = null;
    }

    private void TrySetMicaBackdrop()
    {
        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
    }
}
