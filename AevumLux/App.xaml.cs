using System.Diagnostics;
using AevumLux.Core.Repositories;
using AevumLux.Core.Repositories.Implementations;
using AevumLux.Core.Repositories.Interfaces;
using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;
using AevumLux.Logging;
using AevumLux.Services;
using AevumLux.ViewModels;
using AevumLux.Views.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using Serilog.Extensions.Logging;

namespace AevumLux;

/// <summary>
/// Application entry point. Bootstraps the DI container and launches the shell window.
/// No logic lives here beyond service registration — all behaviour is in services and ViewModels.
/// </summary>
public partial class App : Application
{
    /// <summary>The application-wide service provider. Available after <see cref="OnLaunched"/>.</summary>
    public static IServiceProvider Services { get; private set; } = null!;

    private static ShellWindow? _shellWindow;

    /// <summary>
    /// Lets the minimum log level be changed at runtime (Settings page) without restarting the
    /// app. Shared between Serilog's pipeline and the Microsoft.Extensions.Logging bridge below.
    /// </summary>
    public static readonly Serilog.Core.LoggingLevelSwitch LevelSwitch = new(Serilog.Events.LogEventLevel.Information);

    /// <summary>
    /// Bootstrapped in the constructor so it's available to log exceptions that occur before
    /// <see cref="Services"/> is built (or if building it fails). <see cref="RegisterInfrastructure"/>
    /// wires this same instance into the DI <see cref="ILoggerFactory"/> via AddSerilog, so
    /// application code always logs through the standard ILogger&lt;T&gt; pattern — this field
    /// exists solely for the crash handler's early-failure case, never called directly elsewhere.
    /// </summary>
    private static readonly Serilog.ILogger RootLogger = BuildRootLogger();

    /// <summary>Where the app keeps everything it writes: database, settings, logs and browser data.</summary>
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AevumLux");

    public App()
    {
        InitializeComponent();

        // WebView2 stores its browser data next to the exe by default, which a normal user can't
        // write to when installed under Program Files, leaving the sign-in window blank.
        // Kept with the rest of the app's data, so "Delete my data" in Settings removes it too.
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_USER_DATA_FOLDER",
            Path.Combine(DataFolder, "WebView2"));

        UnhandledException += OnAppUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    private static Serilog.ILogger BuildRootLogger()
    {
        Directory.CreateDirectory(LogPaths.LogFolder);
        return new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LevelSwitch)
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System.Net.Http.HttpClient", Serilog.Events.LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(LogPaths.LogFolder, "aevumlux-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message}{NewLine}{Exception}")
            .CreateLogger();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = BuildServiceProvider();

        Services.GetRequiredService<ILogger<App>>().LogInformation("App started at {StartedAt}", DateTime.Now);

        var providerRepository = Services.GetRequiredService<IProviderRepository>();
        _ = providerRepository.SeedIfMissingAsync(ScenarioProviderSeeds.GetAll());

        var testIdpProcessService = Services.GetRequiredService<ITestIdpProcessService>();
        _ = testIdpProcessService.EnsurePublishedAsync();

        _shellWindow = new ShellWindow();
        _shellWindow.Closed += (_, _) => (Services as IDisposable)?.Dispose();
        _shellWindow.Activate();
    }

    /// <summary>Called when a second copy of the app is started: shows the window of this one.</summary>
    public static void BringToFront()
    {
        var window = _shellWindow;
        window?.DispatcherQueue.TryEnqueue(() =>
        {
            if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
            window.Activate();
        });
    }

    /// <summary>
    /// Closes the database and the log, then deletes the app's data folder. The services are gone
    /// afterwards, so the caller must exit the app. Returns false if something stayed locked.
    /// </summary>
    public static async Task<bool> DeleteUserDataAsync()
    {
        (Services as IDisposable)?.Dispose();
        (RootLogger as IDisposable)?.Dispose();

        // The sign-in window's browser processes can take a moment to let go of their files.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(DataFolder))
                    Directory.Delete(DataFolder, recursive: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500);
            }
        }

        return false;
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        HandleUnhandledException(e.Exception, "App.UnhandledException");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        HandleUnhandledException(e.Exception, "TaskScheduler.UnobservedTaskException");
    }

    private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception ?? new Exception($"Non-exception object thrown: {e.ExceptionObject}");
        HandleUnhandledException(exception, "AppDomain.UnhandledException");
    }

    private void HandleUnhandledException(Exception exception, string source)
    {
        WriteCrashLog(exception, source);
        TryShowCrashDialog();
    }

    private static void WriteCrashLog(Exception exception, string source)
    {
        try
        {
            RootLogger.ForContext<App>().Error(exception, "Unhandled exception via {Source}", source);
        }
        catch
        {
            // Logging must never itself crash the crash handler.
        }
    }

    private void TryShowCrashDialog()
    {
        try
        {
            var window = _shellWindow;
            var xamlRoot = window?.Content?.XamlRoot;
            if (window is null || xamlRoot is null)
                return;

            _ = window.DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = xamlRoot,
                        Title = "Something went wrong",
                        Content = "AevumLux encountered an unexpected error. The details have been saved to the log file.",
                        PrimaryButtonText = "Open Log Folder",
                        CloseButtonText = "Close",
                    };

                    var result = await dialog.ShowAsync();
                    if (result == ContentDialogResult.Primary)
                    {
                        Directory.CreateDirectory(LogPaths.LogFolder);
                        Process.Start("explorer.exe", LogPaths.LogFolder);
                    }
                }
                catch
                {
                    // Never let the crash dialog itself crash the app.
                }
            });
        }
        catch
        {
            // Never let the crash dialog itself crash the app.
        }
    }

    private static IServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();

        RegisterInfrastructure(services);
        RegisterRepositories(services);
        RegisterServices(services);
        RegisterViewModels(services);

        return services.BuildServiceProvider();
    }

    private static void RegisterInfrastructure(IServiceCollection services)
    {
        services.AddLogging(builder =>
        {
            builder.AddDebug();
            builder.AddSerilog(RootLogger, dispose: false);
        });

        var dbPath = Path.Combine(DataFolder, "aevumlux.db");

        services.AddSingleton(_ => new LiteDbContext(dbPath));
        services.AddSingleton<IAppSettingsService>(_ => new AppSettingsService(DataFolder));
        services.AddTransient<RequestTimeoutHandler>();
        services.AddHttpClient<IDiscoveryService, DiscoveryService>().AddHttpMessageHandler<RequestTimeoutHandler>();
        services.AddHttpClient<ITokenActionsService, TokenActionsService>().AddHttpMessageHandler<RequestTimeoutHandler>();
        services.AddHttpClient<ITokenValidationService, TokenValidationService>().AddHttpMessageHandler<RequestTimeoutHandler>();
    }

    private static void RegisterRepositories(IServiceCollection services)
    {
        services.AddSingleton<IProviderRepository, ProviderRepository>();
    }

    private static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<ISessionHistoryService, SessionHistoryService>();
        services.AddSingleton<ITestIdpProcessService, TestIdpProcessService>();
        services.AddTransient<IJwtService, JwtService>();
        services.AddSingleton<IAuthorizationRedirectHandler>(_ =>
            new WebView2AuthorizationRedirectHandler(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
        services.AddHttpClient<IFlowSimulatorService, FlowSimulatorService>().AddHttpMessageHandler<RequestTimeoutHandler>();
    }

    private static void RegisterViewModels(IServiceCollection services)
    {
        services.AddTransient<ProviderPicker>();
        services.AddTransient<ShellViewModel>();
        services.AddTransient<DiscoveryViewModel>();
        services.AddTransient<JwtDecoderViewModel>();
        services.AddTransient<TokenValidatorViewModel>();
        services.AddTransient<TokenActionsViewModel>();
        services.AddTransient<FlowSimulatorViewModel>();
        services.AddTransient<ClaimsInspectorViewModel>();
        services.AddTransient<JwksExplorerViewModel>();
        services.AddTransient<ScopeAnalyserViewModel>();
        services.AddTransient<TokenDiffViewModel>();
        services.AddTransient<ProviderManagerViewModel>();
        services.AddTransient<SessionHistoryViewModel>();
        // One instance, so the test server's log is still there when you come back to Settings.
        services.AddSingleton<SettingsViewModel>();
    }
}
