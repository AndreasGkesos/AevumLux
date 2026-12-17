using System.Collections.ObjectModel;
using System.Diagnostics;
using AevumLux.Core.Services.Interfaces;using AevumLux.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Serilog.Events;

namespace AevumLux.ViewModels;

/// <summary>ViewModel for the Settings page.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private const int MaxLogLines = 500;

    private readonly IAppSettingsService _appSettings;
    private readonly ITestIdpProcessService _testIdp;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly bool _initialized;

    [ObservableProperty]
    private bool _showFlowExplanations;

    public ObservableCollection<string> Themes { get; } = ["Use Windows setting", "Light", "Dark"];

    /// <summary>The theme's position in <see cref="Themes"/>, which is the order of <see cref="AppTheme"/>.</summary>
    [ObservableProperty]
    private int _selectedThemeIndex;

    [ObservableProperty]
    private TestIdpStatus _testIdpStatus;

    /// <summary>Why the test server failed, shown under its status. Empty when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestIdpFailureReason))]
    private string _testIdpFailureReason = string.Empty;

    public bool HasTestIdpFailureReason => TestIdpFailureReason.Length > 0;

    public ObservableCollection<string> TestIdpLog { get; } = [];

    public string TestIdpExecutablePath => _testIdp.ExecutablePath;

    public string TestIdpLocalUrl => _testIdp.LocalUrl;

    public string LogFolderPath => LogPaths.LogFolder;

    /// <summary>The release number, such as 1.6.2. The build adds the commit after a "+", which is left out here.</summary>
    public string AppVersion { get; } = System.Reflection.Assembly.GetExecutingAssembly()
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
        .Select(attribute => attribute.InformationalVersion.Split('+')[0])
        .FirstOrDefault() ?? "unknown";

    public ObservableCollection<string> LogLevels { get; } = ["Debug", "Information", "Warning"];

    [ObservableProperty]
    private string _selectedLogLevel;

    public SettingsViewModel(IAppSettingsService appSettings, ITestIdpProcessService testIdp, ILogger<SettingsViewModel> logger)
    {
        _appSettings = appSettings;
        _testIdp = testIdp;
        _logger = logger;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        _showFlowExplanations = appSettings.ShowFlowExplanations;
        _selectedThemeIndex = (int)appSettings.Theme;
        _testIdpStatus = testIdp.Status;
        _selectedLogLevel = ToDisplayName(App.LevelSwitch.MinimumLevel);

        _testIdp.StatusChanged += HandleTestIdpStatusChanged;
        _testIdp.LogLineReceived += HandleTestIdpLogLineReceived;
        _ = _testIdp.RefreshAsync();

        _initialized = true;
    }

    partial void OnSelectedLogLevelChanged(string value)
    {
        // Logged before applying the new level — a switch to Warning or above would otherwise
        // filter out its own confirmation message the instant the level is raised.
        if (_initialized)
            _logger.LogInformation("Setting changed. Setting={Setting} NewValue={NewValue}", nameof(SelectedLogLevel), value);
        App.LevelSwitch.MinimumLevel = ToLogEventLevel(value);
    }

    private static string ToDisplayName(LogEventLevel level) => level switch
    {
        LogEventLevel.Debug => "Debug",
        LogEventLevel.Warning => "Warning",
        _ => "Information",
    };

    private static LogEventLevel ToLogEventLevel(string displayName) => displayName switch
    {
        "Debug" => LogEventLevel.Debug,
        "Warning" => LogEventLevel.Warning,
        _ => LogEventLevel.Information,
    };

    partial void OnShowFlowExplanationsChanged(bool value)
    {
        _appSettings.ShowFlowExplanations = value;
        if (_initialized)
            _logger.LogInformation("Setting changed. Setting={Setting} NewValue={NewValue}", nameof(ShowFlowExplanations), value);
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        // The ComboBox reports -1 while its list is being rebuilt; keep the current theme then.
        if (value < 0)
            return;

        _appSettings.Theme = (AppTheme)value;
        if (_initialized)
            _logger.LogInformation("Setting changed. Setting={Setting} NewValue={NewValue}", nameof(AppTheme), (AppTheme)value);
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        Directory.CreateDirectory(LogPaths.LogFolder);
        Process.Start("explorer.exe", LogPaths.LogFolder);
    }

    [RelayCommand(CanExecute = nameof(CanStartTestIdp))]
    private Task StartTestIdp() => _testIdp.StartAsync();

    private bool CanStartTestIdp() => TestIdpStatus is TestIdpStatus.Stopped or TestIdpStatus.Failed;

    [RelayCommand(CanExecute = nameof(CanStopTestIdp))]
    private void StopTestIdp() => _testIdp.Stop();

    private bool CanStopTestIdp() => TestIdpStatus is TestIdpStatus.Running or TestIdpStatus.Starting;

    partial void OnTestIdpStatusChanged(TestIdpStatus value)
    {
        TestIdpFailureReason = value == TestIdpStatus.Failed ? _testIdp.FailureReason ?? string.Empty : string.Empty;
        StartTestIdpCommand.NotifyCanExecuteChanged();
        StopTestIdpCommand.NotifyCanExecuteChanged();
    }

    private void HandleTestIdpStatusChanged(object? sender, TestIdpStatus status) =>
        _dispatcherQueue.TryEnqueue(() => TestIdpStatus = status);

    private void HandleTestIdpLogLineReceived(object? sender, string line) =>
        _dispatcherQueue.TryEnqueue(() =>
        {
            TestIdpLog.Add(line);
            while (TestIdpLog.Count > MaxLogLines)
                TestIdpLog.RemoveAt(0);
        });
}
