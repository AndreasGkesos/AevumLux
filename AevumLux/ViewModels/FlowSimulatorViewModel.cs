using System.Collections.ObjectModel;
using System.Text.Json;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;
using AevumLux.Core.Repositories.Interfaces;
using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace AevumLux.ViewModels;

/// <summary>Which OAuth 2.0 / OIDC flow the Flow Simulator page is currently set to run.</summary>
public enum SimulatedFlowType
{
    ClientCredentials,
    AuthorizationCodePkce,
    RefreshToken,
    DeviceCode,
    Implicit,
    ResourceOwnerPassword,
}

/// <summary>
/// ViewModel for the Flow Simulator page. Drives real, live HTTP calls (and, for Authorization
/// Code + PKCE, a real browser redirect) against whatever OIDC provider is selected — nothing
/// here is scripted or simulated in the "fake data" sense; "simulate" means "walk through the
/// flow step by step", not "fake the network calls".
/// </summary>
public sealed partial class FlowSimulatorViewModel : ObservableObject
{
    private readonly IFlowSimulatorService _flowSimulatorService;
    private readonly IDiscoveryService _discoveryService;
    private readonly ProviderPicker _providerPicker;
    private readonly ISessionHistoryService _sessionHistory;
    private readonly IAppSettingsService _appSettings;
    private readonly ITestIdpProcessService _testIdp;
    private readonly ILogger<FlowSimulatorViewModel> _logger;
    private readonly DispatcherQueue _dispatcherQueue;

    /// <summary>
    /// Whether to show the scenario/provider picker and per-step teaching text (explanations,
    /// deprecation warnings) alongside the real request/response data. Mirrors
    /// <see cref="IAppSettingsService.ShowFlowExplanations"/> and updates live if changed on
    /// the Settings page while this page is open. The manual Issuer URL/Client ID/etc. fields
    /// and the request/response data are the actual debugging tool and are never hidden.
    /// </summary>
    [ObservableProperty]
    private bool _showExplanations;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSecretOptions))]
    [NotifyPropertyChangedFor(nameof(ShowSignInParameters))]
    [NotifyPropertyChangedFor(nameof(ShowTokenParameters))]
    [NotifyPropertyChangedFor(nameof(SignInParametersHeader))]
    [NotifyPropertyChangedFor(nameof(ExtraTabTitle))]
    [NotifyPropertyChangedFor(nameof(ShowBrowserOption))]
    [NotifyPropertyChangedFor(nameof(ShowRedirectUri))]
    private SimulatedFlowType _selectedFlow = SimulatedFlowType.ClientCredentials;

    /// <summary>
    /// The user's own providers from Provider Manager, then the seeded scenario providers
    /// (paired with AevumLux.TestIdentityServer). Selecting one is a convenience that autofills
    /// the fields below, never the only way to fill them in. The first entry is always the
    /// "type your own" placeholder.
    /// </summary>
    public ObservableCollection<OidcProvider?> Providers { get; } = [];

    [ObservableProperty]
    private OidcProvider? _selectedProvider;

    /// <summary>Issuer URL — autofilled when a scenario provider is picked, always editable.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private string _issuerUrl = string.Empty;

    /// <summary>Client ID — autofilled when a scenario provider is picked, always editable.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private string _clientId = string.Empty;

    /// <summary>Redirect URI — autofilled when a scenario provider is picked, always editable.</summary>
    [ObservableProperty]
    private string _redirectUri = "http://localhost:7890/callback";

    /// <summary>Space-delimited scopes — autofilled when a scenario provider is picked, always editable.</summary>
    [ObservableProperty]
    private string _scope = string.Empty;

    /// <summary>
    /// Client secret entered by the user for this run. Not persisted — scenario providers
    /// don't store secrets (see SCENARIOS.md for the values to type in), and real providers'
    /// stored secret is encrypted at rest and only ever decrypted for an actual request.
    /// </summary>
    [ObservableProperty]
    private string _clientSecret = string.Empty;

    /// <summary>Refresh token entered by the user, used only when SelectedFlow is RefreshToken.</summary>
    [ObservableProperty]
    private string _refreshTokenInput = string.Empty;

    /// <summary>Username entered by the user, used only when SelectedFlow is ResourceOwnerPassword.</summary>
    [ObservableProperty]
    private string _username = string.Empty;

    /// <summary>Password entered by the user, used only when SelectedFlow is ResourceOwnerPassword.
    /// Not persisted, same as ClientSecret — see SCENARIOS.md for the ropc- scenario's fixed test credentials.</summary>
    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasResult;

    public bool ShowEmptyState => !HasResult && !IsBusy && Steps.Count == 0;

    public ObservableCollection<FlowStep> Steps { get; } = [];

    /// <summary>The final access token from the last successful step, if any — feeds the
    /// "Decode this token" shortcut and the Refresh Token flow's input field.</summary>
    [ObservableProperty]
    private string _lastAccessToken = string.Empty;

    [ObservableProperty]
    private string _lastRefreshToken = string.Empty;

    [ObservableProperty]
    private bool _hasAccessToken;

    /// <summary>Every token the run's responses carried (access, ID and refresh), one tile each, in that order.</summary>
    public ObservableCollection<ReturnedToken> ReturnedTokens { get; } = [];

    /// <summary>
    /// True when the Issuer URL points at the bundled local test IdP and it isn't currently
    /// running — drives a friendly "start it" prompt instead of letting the run fail with a
    /// raw connection error. Never true for a real/remote provider's issuer URL.
    /// </summary>
    [ObservableProperty]
    private bool _testIdpNeedsStart;

    public FlowSimulatorViewModel(
        IFlowSimulatorService flowSimulatorService,
        IDiscoveryService discoveryService,
        ProviderPicker providerPicker,
        ISessionHistoryService sessionHistory,
        IAppSettingsService appSettings,
        ITestIdpProcessService testIdp,
        ILogger<FlowSimulatorViewModel> logger)
    {
        _flowSimulatorService = flowSimulatorService;
        _discoveryService = discoveryService;
        _providerPicker = providerPicker;
        _sessionHistory = sessionHistory;
        _appSettings = appSettings;
        _testIdp = testIdp;
        _logger = logger;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _showExplanations = appSettings.ShowFlowExplanations;
        _appSettings.ShowFlowExplanationsChanged += (_, show) => ShowExplanations = show;
        _testIdp.StatusChanged += (_, _) => _dispatcherQueue.TryEnqueue(RefreshTestIdpNeedsStart);
        _providersLoaded = LoadProvidersAsync();
    }

    private readonly Task _providersLoaded;

    /// <summary>Selects a test scenario, once the list of providers is there.</summary>
    public async Task SelectScenarioAsync(string scenarioId)
    {
        await _providersLoaded;
        // The page is kept between visits: clear first, so the fields are filled again.
        SelectedProvider = null;
        SelectedProvider = Providers.FirstOrDefault(p => p?.Id == scenarioId);
    }

    private bool _keepFields;

    /// <summary>
    /// Picks up providers added or edited since the page was last shown. What is typed in the fields
    /// stays, unless the selected provider itself was changed.
    /// </summary>
    public async Task ReloadProvidersAsync()
    {
        await _providersLoaded;
        var before = SelectedProvider;
        await LoadProvidersAsync();
        if (before is null)
            return;

        var after = Providers.FirstOrDefault(p => p?.Id == before.Id);
        _keepFields = after is not null && JsonSerializer.Serialize(after) == JsonSerializer.Serialize(before);
        SelectedProvider = after;
        _keepFields = false;
    }

    private bool TargetsLocalTestIdp() =>
        IssuerUrl.Contains(_testIdp.LocalUrl, StringComparison.OrdinalIgnoreCase);

    private void RefreshTestIdpNeedsStart() =>
        TestIdpNeedsStart = TargetsLocalTestIdp() &&
            _testIdp.Status is not (TestIdpStatus.Running or TestIdpStatus.RunningExternally);

    partial void OnIssuerUrlChanged(string value)
    {
        RefreshTestIdpNeedsStart();

        // The IdP may have been started (or stopped) outside the app.
        if (TargetsLocalTestIdp())
            _ = _testIdp.RefreshAsync();
    }

    [RelayCommand]
    private Task StartTestIdp() => _testIdp.StartAsync();

    private async Task LoadProvidersAsync()
    {
        Providers.Clear();
        // First entry is null: "Type your own" — leaves the fields as manual entry.
        foreach (var provider in await _providerPicker.LoadAsync(includeScenarios: true))
            Providers.Add(provider);
    }

    partial void OnSelectedFlowChanged(SimulatedFlowType value)
    {
        OnPropertyChanged(nameof(ShowScenarioSecretNote));
        RunCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedProviderChanged(OidcProvider? value)
    {
        if (value is not null && !_keepFields)
        {
            // A saved provider may leave the optional fields empty; keep what is typed then.
            IssuerUrl = value.IssuerUrl;
            // A secret belongs to one client, and sending it for a public client is an error.
            ClientSecret = string.Empty;
            // A password or refresh token must never reach another provider.
            Password = string.Empty;
            RefreshTokenInput = string.Empty;
            SecretInHeader = value.SecretInHeader;
            SendAsBrowserApp = value.SendAsBrowserApp;
            // So are extra parameters: another provider's would be wrong here.
            SignInParameters = value.SignInParameters ?? string.Empty;
            TokenParameters = value.TokenParameters ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(value.ClientId)) ClientId = value.ClientId;
            if (!string.IsNullOrWhiteSpace(value.RedirectUri)) RedirectUri = value.RedirectUri;
            if (!string.IsNullOrWhiteSpace(value.Scopes)) Scope = value.Scopes;
            // A test scenario is written for one flow; a saved provider can be used with any.
            if (value.Source == ProviderSource.Scenario) SelectedFlow = ScenarioFlow(value) ?? SelectedFlow;
        }

        OnPropertyChanged(nameof(ShowScenarioSecretNote));

        RunCommand.NotifyCanExecuteChanged();
    }

    private static SimulatedFlowType? ScenarioFlow(OidcProvider scenario) => scenario.Id.Split('-') switch
    {
        [_, "cc", ..] => SimulatedFlowType.ClientCredentials,
        [_, "ac", ..] => SimulatedFlowType.AuthorizationCodePkce,
        [_, "dc", ..] => SimulatedFlowType.DeviceCode,
        [_, "implicit", ..] => SimulatedFlowType.Implicit,
        [_, "ropc", ..] => SimulatedFlowType.ResourceOwnerPassword,
        _ => null,
    };

    /// <summary>True for a test scenario whose client has a secret, to say where to find it.</summary>
    public bool ShowScenarioSecretNote =>
        SelectedProvider is { Source: ProviderSource.Scenario } scenario
        && ShowSecretOptions
        && (scenario.Id.StartsWith("scenario-cc-") || scenario.Id.StartsWith("scenario-ropc-") || scenario.Id == "scenario-ac-confidential");

    /// <summary>Implicit never has a client secret; every other flow can.</summary>
    public bool ShowSecretOptions => SelectedFlow != SimulatedFlowType.Implicit;

    [ObservableProperty]
    private bool _secretInHeader;

    /// <summary>Send the requests as a single-page app would, and report whether a browser would let it read the answers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRedirectUri))]
    private bool _sendAsBrowserApp;

    /// <summary>Only the flows a browser app runs have a browser check: signing in, and renewing.</summary>
    public bool ShowBrowserOption => SelectedFlow is SimulatedFlowType.AuthorizationCodePkce or SimulatedFlowType.RefreshToken;

    /// <summary>
    /// The redirect URI belongs to the flows that send the person away and back. A refresh has no use for it
    /// except to say which web origin the app runs on, for the browser check.
    /// </summary>
    public bool ShowRedirectUri =>
        SelectedFlow is SimulatedFlowType.AuthorizationCodePkce or SimulatedFlowType.Implicit
        || (SelectedFlow == SimulatedFlowType.RefreshToken && SendAsBrowserApp);

    /// <summary>Off by default: the Scope box usually still holds what the sign-in asked for.</summary>
    [ObservableProperty]
    private bool _sendScopeOnRefresh;

    /// <summary>Provider-specific parameters for the sign-in or device request.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtraTabTitle))]
    private string _signInParameters = string.Empty;

    /// <summary>Provider-specific parameters for token requests.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtraTabTitle))]
    private string _tokenParameters = string.Empty;

    /// <summary>The tab's name, with a count so parameters aren't sent from a tab nobody is looking at.</summary>
    public string ExtraTabTitle
    {
        get
        {
            var count = CountLines(ShowSignInParameters ? SignInParameters : null) + CountLines(ShowTokenParameters ? TokenParameters : null);
            return count == 0 ? "Extra parameters" : $"Extra parameters ({count})";
        }
    }

    private static int CountLines(string? text) =>
        text?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length ?? 0;

    public bool ShowSignInParameters =>
        SelectedFlow is SimulatedFlowType.AuthorizationCodePkce or SimulatedFlowType.Implicit or SimulatedFlowType.DeviceCode;

    public bool ShowTokenParameters => SelectedFlow != SimulatedFlowType.Implicit;

    public string SignInParametersHeader => SelectedFlow == SimulatedFlowType.DeviceCode
        ? "Extra parameters for the device request, to the device authorization endpoint (optional, one name=value per line)"
        : "Extra parameters for the sign-in request, to /authorize (optional, one name=value per line)";

    /// <summary>Something wrong that does not stop the run, such as a mismatched issuer.</summary>
    [ObservableProperty]
    private string? _warningMessage;

    [RelayCommand(CanExecute = nameof(CanRun), IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(IssuerUrl) || string.IsNullOrWhiteSpace(ClientId))
            return;

        ErrorMessage = null;
        WarningMessage = null;
        HasResult = false;
        HasAccessToken = false;
        LastAccessToken = string.Empty;
        LastRefreshToken = string.Empty;
        ReturnedTokens.Clear();
        Steps.Clear();
        IsBusy = true;

        // Captured up front: the fields stay editable while a browser-based flow is waiting.
        var flow = SelectedFlow;
        var issuer = IssuerUrl.Trim();
        var clientId = ClientId.Trim();
        var input = CaptureInput();
        var secret = ClientSecret.Trim();
        var username = Username.Trim();
        var password = Password;
        var refreshToken = RefreshTokenInput.Trim();
        var redirectUri = RedirectUri.Trim();
        var scopes = flow == SimulatedFlowType.RefreshToken && !SendScopeOnRefresh ? string.Empty : Scope.Trim();
        var secretInHeader = SecretInHeader;
        var sendAsBrowserApp = ShowBrowserOption && SendAsBrowserApp;
        var signInParameters = ShowSignInParameters ? SignInParameters : null;
        var tokenParameters = ShowTokenParameters ? TokenParameters : null;

        try
        {
            if (TargetsLocalTestIdp())
                await _testIdp.RefreshAsync();

            // Built fresh from the editable fields every run — whether they came from picking
            // a scenario provider (autofill) or were hand-typed against any other IdP, real or
            // local. Flow Simulator never depends on a saved OidcProvider to function.
            var runProvider = new OidcProvider
            {
                IssuerUrl = issuer,
                ClientId = clientId,
                RedirectUri = redirectUri,
                Scopes = scopes,
                SecretInHeader = secretInHeader,
                SendAsBrowserApp = sendAsBrowserApp,
                SignInParameters = signInParameters,
                TokenParameters = tokenParameters,
            };

            // Checked before anything is sent, so a typing mistake never reaches the provider.
            ExtraParameters.Parse(runProvider.SignInParameters);
            ExtraParameters.Parse(runProvider.TokenParameters);

            _logger.LogInformation(
                "Flow started. FlowType={FlowType} Provider={IssuerUrl}",
                flow,
                runProvider.IssuerUrl);

            var discovery = await _discoveryService.FetchDiscoveryDocumentAsync(runProvider.IssuerUrl, cancellationToken);
            WarningMessage = discovery.IssuerMismatch(runProvider.IssuerUrl);

            IAsyncEnumerable<FlowStep> stepStream = flow switch
            {
                SimulatedFlowType.ClientCredentials =>
                    _flowSimulatorService.SimulateClientCredentialsAsync(runProvider, discovery, secret, cancellationToken),
                SimulatedFlowType.AuthorizationCodePkce =>
                    _flowSimulatorService.SimulateAuthorizationCodePkceAsync(runProvider, discovery, secret, cancellationToken),
                SimulatedFlowType.RefreshToken =>
                    _flowSimulatorService.SimulateRefreshTokenAsync(runProvider, discovery, refreshToken, secret, cancellationToken),
                SimulatedFlowType.DeviceCode =>
                    _flowSimulatorService.SimulateDeviceCodeAsync(runProvider, discovery, secret, cancellationToken),
                SimulatedFlowType.Implicit =>
                    _flowSimulatorService.SimulateImplicitAsync(runProvider, discovery, cancellationToken),
                SimulatedFlowType.ResourceOwnerPassword =>
                    _flowSimulatorService.SimulateResourceOwnerPasswordAsync(runProvider, discovery, username, password, secret, cancellationToken),
                _ => throw new InvalidOperationException($"Unhandled flow type: {flow}"),
            };

            await foreach (var step in stepStream)
            {
                var existingIndex = Steps.ToList().FindIndex(s => s.StepNumber == step.StepNumber);
                if (existingIndex >= 0)
                    Steps[existingIndex] = step;
                else
                    Steps.Add(step);

                HasResult = true;

                // Steps are yielded twice in some flows (InProgress, then Success/Failed once
                // the request completes) — only log terminal states to avoid double-logging.
                if (step.Status == FlowStepStatus.Success)
                {
                    _logger.LogInformation("Flow step succeeded. FlowType={FlowType} Step={StepTitle}", flow, step.Title);
                }
                else if (step.Status == FlowStepStatus.Failed)
                {
                    _logger.LogWarning(
                        "Flow step failed. FlowType={FlowType} Step={StepTitle} ErrorCode={ErrorCode} Reason={Reason}",
                        flow,
                        step.Title,
                        step.Error?.ErrorCode,
                        step.Error?.PlainEnglishExplanation);
                }

                if (step.Status == FlowStepStatus.Success && step.Response?.Body is not null)
                    TryExtractTokens(step.Response.Body);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            ErrorMessage = "Cancelled.";
        }
        // Discovery failed, before there is any step to show it on.
        catch (HttpRequestException ex) when (Steps.Count == 0)
        {
            ErrorMessage = ex.Message;
        }
        catch (FormatException ex) when (Steps.Count == 0)
        {
            ErrorMessage = ex.Message;
        }
        // A request failed part-way through (a timeout, a dropped connection).
        catch (HttpRequestException ex)
        {
            ErrorMessage = ex.Message;
            FailUnfinishedSteps(ex.Message);
            _logger.LogWarning("Flow request failed. FlowType={FlowType} Reason={Reason}", flow, ex.Message);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Unexpected error: {ex.Message}";
            FailUnfinishedSteps(ex.Message);
            _logger.LogError(ex, "Flow run failed unexpectedly. FlowType={FlowType}", flow);
        }
        finally
        {
            // Some steps report a closed popup themselves instead of throwing.
            if (cancellationToken.IsCancellationRequested)
                ErrorMessage = "Cancelled.";
            RecordRun(flow, issuer, clientId, input);
            IsBusy = false;
            OnPropertyChanged(nameof(ShowEmptyState));
        }
    }

    /// <summary>What the user typed, limited to the fields the selected flow actually uses.</summary>
    private object CaptureInput()
    {
        var usesSecret = SelectedFlow is not SimulatedFlowType.Implicit;
        var usesPassword = SelectedFlow is SimulatedFlowType.ResourceOwnerPassword;

        return new
        {
            flow = SelectedFlow.ToString(),
            issuerUrl = IssuerUrl.Trim(),
            clientId = ClientId.Trim(),
            redirectUri = ShowRedirectUri ? RedirectUri.Trim() : null,
            scope = SelectedFlow is SimulatedFlowType.RefreshToken && !SendScopeOnRefresh ? null : Scope.Trim(),
            clientSecret = usesSecret ? ClientSecret.Trim() : null,
            secretInHeader = usesSecret && SecretInHeader,
            sendAsBrowserApp = ShowBrowserOption && SendAsBrowserApp,
            signInParameters = ShowSignInParameters && !string.IsNullOrWhiteSpace(SignInParameters) ? SignInParameters : null,
            tokenParameters = ShowTokenParameters && !string.IsNullOrWhiteSpace(TokenParameters) ? TokenParameters : null,
            username = usesPassword ? Username.Trim() : null,
            password = usesPassword ? Password : null,
            refreshToken = SelectedFlow is SimulatedFlowType.RefreshToken ? RefreshTokenInput.Trim() : null,
        };
    }

    private void RecordRun(SimulatedFlowType flow, string issuer, string clientId, object input)
    {
        var outcome = ErrorMessage is not null || Steps.Any(s => s.Status == FlowStepStatus.Failed) ? "failed"
            // Skipped is a browser step that wasn't seen, for example when already signed in.
            : Steps.Count > 0 && Steps.All(s => s.Status is FlowStepStatus.Success or FlowStepStatus.Skipped) ? "succeeded"
            : "incomplete";

        var steps = Steps.Select(s => new
        {
            step = s.StepNumber,
            title = s.Title,
            status = s.Status,
            request = s.Request is null ? null : new
            {
                method = s.Request.Method,
                url = s.Request.Url,
                headers = s.Request.Headers.Count > 0 ? s.Request.Headers : null,
                body = s.Request.Body,
            },
            response = s.Response is null ? null : new
            {
                statusCode = s.Response.StatusCode,
                body = HistoryPayload.AsJsonIfPossible(s.Response.Body),
            },
            error = s.Error,
        }).ToList();

        _sessionHistory.AddEntry(
            SessionEntryType.FlowSimulated,
            $"{flow} {outcome} — {clientId} @ {issuer}",
            HistoryPayload.Create(input, steps.Count > 0 ? new { steps } : null, ErrorMessage));
    }

    private bool CanRun() =>
        !string.IsNullOrWhiteSpace(IssuerUrl) &&
        !string.IsNullOrWhiteSpace(ClientId) &&
        !IsBusy &&
        SelectedFlow switch
        {
            SimulatedFlowType.ClientCredentials => true,
            SimulatedFlowType.AuthorizationCodePkce => true,
            SimulatedFlowType.RefreshToken => !string.IsNullOrWhiteSpace(RefreshTokenInput),
            SimulatedFlowType.DeviceCode => true,
            SimulatedFlowType.Implicit => true,
            SimulatedFlowType.ResourceOwnerPassword => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password),
            _ => false,
        };

    partial void OnIsBusyChanged(bool value)
    {
        RunCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    partial void OnRefreshTokenInputChanged(string value) => RunCommand.NotifyCanExecuteChanged();

    partial void OnUsernameChanged(string value) => RunCommand.NotifyCanExecuteChanged();

    partial void OnPasswordChanged(string value) => RunCommand.NotifyCanExecuteChanged();

    /// <summary>A run that ends on an error must not leave a card spinning.</summary>
    private void FailUnfinishedSteps(string reason)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (step.Status != FlowStepStatus.InProgress)
                continue;

            step.Status = FlowStepStatus.Failed;
            step.CompletedAt = DateTime.UtcNow;
            step.Error ??= new FlowError
            {
                ErrorCode = "request_failed",
                RawResponse = reason,
                PlainEnglishExplanation = reason,
                LikelyCauses = ["The provider is not reachable or did not answer in time"],
                ActionableFix = "Check the address and the provider, then run it again.",
            };
            Steps[i] = step;
        }
    }

    private void TryExtractTokens(string body)
    {
        string? accessToken = null, idToken = null, refreshToken = null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            accessToken = ReadString(root, "access_token");
            idToken = ReadString(root, "id_token");
            refreshToken = ReadString(root, "refresh_token");
        }
        catch (JsonException)
        {
            // Implicit flow: the tokens are in the redirect address after the '#', not in a JSON body.
            var hash = body.IndexOf('#');
            if (hash >= 0)
            {
                var fragment = System.Web.HttpUtility.ParseQueryString(body[(hash + 1)..]);
                accessToken = fragment["access_token"];
                idToken = fragment["id_token"];
            }
        }

        if (!string.IsNullOrEmpty(accessToken))
        {
            LastAccessToken = accessToken;
            HasAccessToken = true;
        }

        if (!string.IsNullOrEmpty(refreshToken))
            LastRefreshToken = refreshToken;

        ShowToken("Access Token", accessToken);
        ShowToken("ID Token", idToken);
        ShowToken("Refresh Token", refreshToken);
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Adds a tile for the token, or replaces the one already there when a later step returns a newer one.</summary>
    private void ShowToken(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;

        var existing = ReturnedTokens.ToList().FindIndex(t => t.Name == name);
        if (existing >= 0)
        {
            ReturnedTokens[existing] = new ReturnedToken(name, value);
            return;
        }

        // Access, then ID, then refresh, whichever order the responses came in.
        string[] order = ["Access Token", "ID Token", "Refresh Token"];
        var position = ReturnedTokens.Count(t => Array.IndexOf(order, t.Name) < Array.IndexOf(order, name));
        ReturnedTokens.Insert(position, new ReturnedToken(name, value));
    }
}

/// <summary>A token returned by a flow, shown in a tile under the steps.</summary>
public sealed record ReturnedToken(string Name, string Value);
