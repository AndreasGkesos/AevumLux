using System.Collections.ObjectModel;
using System.Text.Json;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace AevumLux.ViewModels;

/// <summary>ViewModel for the Token Validator page.</summary>
public sealed partial class TokenValidatorViewModel : ObservableObject
{
    private readonly ITokenValidationService _tokenValidationService;
    private readonly ISessionHistoryService _sessionHistory;
    private readonly ILogger<TokenValidatorViewModel> _logger;
    private readonly ProviderPicker _providerPicker;

    /// <summary>Saved providers for the optional picker; first entry is the "type your own" placeholder.</summary>
    public ObservableCollection<OidcProvider?> Providers { get; } = [];

    [ObservableProperty]
    private OidcProvider? _selectedProvider;

    async partial void OnSelectedProviderChanged(OidcProvider? value)
    {
        if (value is null) return;

        ExpectedIssuer = value.IssuerUrl;
        try
        {
            ErrorMessage = null;
            var resolved = await _providerPicker.ResolveAsync(value);
            ExpectedIssuer = resolved.Issuer;
            JwksUri = resolved.JwksUri;
            LoadKeysIfOpen();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not resolve JWKS URI for saved provider. ProviderUrl={ProviderUrl}", value.IssuerUrl);
            ErrorMessage = $"Couldn't find a JWKS URI for '{value.Name}': {ex.Message}";
        }
    }

    /// <summary>The provider's signing keys, shown on the second tab.</summary>
    public JwksExplorerViewModel Explorer { get; }

    // Keys on screen belong to one JWKS URI, and the highlighted one to one token.
    partial void OnJwksUriChanged(string value) => Explorer.Reset();

    partial void OnRawTokenChanged(string value) => Explorer.Reset();

    /// <summary>Set by the page. The keys are only fetched while someone is looking at them.</summary>
    [ObservableProperty]
    private bool _isKeysTabOpen;

    partial void OnIsKeysTabOpenChanged(bool value) => LoadKeysIfOpen();

    /// <summary>Fetches the keys if their tab is open, a JWKS URI is filled in and they aren't loaded yet.</summary>
    public void LoadKeysIfOpen()
    {
        if (IsKeysTabOpen && !Explorer.HasResult && !Explorer.IsBusy && !IsBusy && !string.IsNullOrWhiteSpace(JwksUri))
            _ = Explorer.LoadAsync(JwksUri.Trim(), RawToken, CancellationToken.None);
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    private string _rawToken = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    private string _jwksUri = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    private string _expectedIssuer = string.Empty;

    [ObservableProperty]
    private string _expectedAudience = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasResult;

    [ObservableProperty]
    private bool _isTokenValid;

    [ObservableProperty]
    private string _summary = string.Empty;

    public bool ShowEmptyState => !HasResult && !IsBusy;

    public ObservableCollection<ValidationCheck> Checks { get; } = [];

    public TokenValidatorViewModel(ITokenValidationService tokenValidationService, ISessionHistoryService sessionHistory, ILogger<TokenValidatorViewModel> logger, ProviderPicker providerPicker, JwksExplorerViewModel explorer)
    {
        Explorer = explorer;
        _providerPicker = providerPicker;
        _tokenValidationService = tokenValidationService;
        _sessionHistory = sessionHistory;
        _logger = logger;
        _ = LoadProvidersAsync();
    }

    private async Task LoadProvidersAsync()
    {
        foreach (var provider in await _providerPicker.LoadAsync())
            Providers.Add(provider);
    }

    [RelayCommand(CanExecute = nameof(CanValidate))]
    private async Task ValidateAsync(CancellationToken cancellationToken)
    {
        ErrorMessage = null;
        HasResult = false;
        Checks.Clear();
        IsBusy = true;

        var token = TokenShape.Clean(RawToken);
        var jwksUri = JwksUri.Trim();
        var issuer = ExpectedIssuer.Trim();
        var audience = string.IsNullOrWhiteSpace(ExpectedAudience) ? null : ExpectedAudience.Trim();

        object? outcome = null;
        var verdict = "Error";

        _logger.LogInformation("Token validation started. Issuer={Issuer} Audience={Audience}", issuer, audience);

        try
        {
            var result = await _tokenValidationService.ValidateAsync(token, jwksUri, issuer, audience, cancellationToken);

            foreach (var check in result.Checks)
                Checks.Add(check);

            IsTokenValid = result.IsValid;
            Summary = result.Summary;
            HasResult = true;

            await Explorer.LoadAsync(jwksUri, token, cancellationToken);

            verdict = result.IsValid ? "Passed" : "Failed";
            outcome = new { valid = result.IsValid, summary = result.Summary, checks = result.Checks };

            if (result.IsValid)
            {
                _logger.LogInformation("Token validation passed. Issuer={Issuer} Audience={Audience}", issuer, audience);
            }
            else
            {
                var reason = string.Join("; ", result.Checks.Where(c => c.Failed).Select(c => $"{c.Name}: {c.FailureReason}"));
                _logger.LogWarning("Token validation failed. Issuer={Issuer} Audience={Audience} Reason={Reason}", issuer, audience, reason);
            }
        }
        catch (HttpRequestException ex)
        {
            ErrorMessage = $"Could not fetch the JWKS document. Check the URL and your connection.\n\nDetail: {ex.Message}";
            _logger.LogWarning(ex, "Token validation failed: could not fetch JWKS. Issuer={Issuer}", issuer);
        }
        catch (FormatException ex)
        {
            ErrorMessage = $"Invalid token format. Make sure you paste a complete JWT.\n\nDetail: {ex.Message}";
            _logger.LogWarning(ex, "Token validation failed: invalid token format. Issuer={Issuer}", issuer);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Unexpected error: {ex.Message}";
            _logger.LogError(ex, "Token validation failed unexpectedly. Issuer={Issuer}", issuer);
        }
        finally
        {
            _sessionHistory.AddEntry(
                SessionEntryType.TokenValidated,
                $"Validation: {verdict} — {issuer}",
                HistoryPayload.Create(new { token, jwksUri, expectedIssuer = issuer, expectedAudience = audience }, outcome, ErrorMessage));
            IsBusy = false;
        }
    }

    private bool CanValidate() =>
        !string.IsNullOrWhiteSpace(RawToken) &&
        !string.IsNullOrWhiteSpace(JwksUri) &&
        !string.IsNullOrWhiteSpace(ExpectedIssuer) &&
        !IsBusy;
}
