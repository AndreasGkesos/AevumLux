using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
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

    /// <summary>Shown when the token was issued by someone other than the provider typed in; pressing the same button again sends it anyway.</summary>
    [ObservableProperty]
    private string? _warningMessage;

    private string? _acknowledgedMismatch;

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

    /// <summary>The iss claim of a JWT, read without checking anything, or null for a token that is not one.</summary>
    private static string? TokenIssuer(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return document.RootElement.TryGetProperty("iss", out var iss) && iss.ValueKind == JsonValueKind.String ? iss.GetString() : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public async Task RunAsync(TokenAction action)
    {
        if (!CanRun) return;

        ErrorMessage = null;
        WarningMessage = null;

        var typedIssuer = IssuerUrl.Trim();
        var tokenIssuer = TokenIssuer(Token.Trim());
        if (tokenIssuer is not null
            && !typedIssuer.Contains('{')
            && !string.Equals(tokenIssuer.TrimEnd('/'), typedIssuer.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            && _acknowledgedMismatch != $"{action}|{typedIssuer}|{tokenIssuer}")
        {
            _acknowledgedMismatch = $"{action}|{typedIssuer}|{tokenIssuer}";
            WarningMessage = $"Nothing was sent. This token says it was issued by '{tokenIssuer}', but the provider entered here is '{typedIssuer}'. Sending it there hands the token (and the client secret, if any) to a server that did not issue it. Press the button again to send it anyway.";
            return;
        }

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
