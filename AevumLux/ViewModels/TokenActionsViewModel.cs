using System.Collections.ObjectModel;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace AevumLux.ViewModels;

/// <summary>ViewModel for the Token Actions page.</summary>
public sealed partial class TokenActionsViewModel : ObservableObject
{
    private readonly ITokenActionsService _tokenActions;
    private readonly IDiscoveryService _discoveryService;
    private readonly ISessionHistoryService _sessionHistory;
    private readonly ILogger<TokenActionsViewModel> _logger;
    private readonly ProviderPicker _providerPicker;

    /// <summary>Saved providers and the bundled test IdP; first entry is the "type your own" placeholder.</summary>
    public ObservableCollection<OidcProvider?> Providers { get; } = [];

    [ObservableProperty]
    private OidcProvider? _selectedProvider;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    private string _issuerUrl = string.Empty;

    [ObservableProperty]
    private string _clientId = string.Empty;

    [ObservableProperty]
    private string _clientSecret = string.Empty;

    [ObservableProperty]
    private bool _secretInHeader;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    private string _token = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private FlowStep? _result;

    public bool CanRun => !IsBusy && !string.IsNullOrWhiteSpace(IssuerUrl) && !string.IsNullOrWhiteSpace(Token);

    public TokenActionsViewModel(ITokenActionsService tokenActions, IDiscoveryService discoveryService, ISessionHistoryService sessionHistory, ILogger<TokenActionsViewModel> logger, ProviderPicker providerPicker)
    {
        _tokenActions = tokenActions;
        _discoveryService = discoveryService;
        _sessionHistory = sessionHistory;
        _logger = logger;
        _providerPicker = providerPicker;
        _ = LoadProvidersAsync();
    }

    partial void OnSelectedProviderChanged(OidcProvider? value)
    {
        if (value is null) return;

        IssuerUrl = value.IssuerUrl;
        // A secret belongs to one client.
        ClientSecret = string.Empty;
        if (!string.IsNullOrWhiteSpace(value.ClientId)) ClientId = value.ClientId;
        SecretInHeader = value.SecretInHeader;
    }

    private async Task LoadProvidersAsync()
    {
        foreach (var provider in await _providerPicker.LoadAsync())
            Providers.Add(provider);
    }

    public async Task RunAsync(TokenAction action)
    {
        if (!CanRun) return;

        ErrorMessage = null;
        Result = null;
        IsBusy = true;

        var issuer = IssuerUrl.Trim();
        var provider = new OidcProvider { IssuerUrl = issuer, ClientId = ClientId.Trim(), SecretInHeader = SecretInHeader };
        var token = Token.Trim();
        var secret = ClientSecret.Trim();

        try
        {
            var discovery = await _discoveryService.FetchDiscoveryDocumentAsync(issuer);
            Result = await _tokenActions.RunAsync(action, discovery, provider, token, secret);
            _logger.LogInformation("Token action finished. Action={Action} Issuer={Issuer} Status={Status}", action, issuer, Result.Response?.StatusCode);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            _logger.LogWarning("Token action failed. Action={Action} Issuer={Issuer} Reason={Reason}", action, issuer, ex.Message);
        }
        finally
        {
            _sessionHistory.AddEntry(
                SessionEntryType.TokenAction,
                $"{action}: {Result?.Response?.StatusCode.ToString() ?? "error"} — {issuer}",
                HistoryPayload.Create(
                    new { action = action.ToString(), issuerUrl = issuer, clientId = provider.ClientId, clientSecret = secret, secretInHeader = provider.SecretInHeader, token },
                    Result is null ? null : new { request = Result.Request, status = Result.Response?.StatusCode, response = Result.Response?.Body is { } body ? HistoryPayload.AsJsonIfPossible(body) : null },
                    ErrorMessage));
            IsBusy = false;
        }
    }
}
