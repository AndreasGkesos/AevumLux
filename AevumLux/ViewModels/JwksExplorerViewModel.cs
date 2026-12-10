using System.Collections.ObjectModel;
using System.Text.Json;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace AevumLux.ViewModels;

/// <summary>ViewModel for the Signing keys tab of Token Validator.</summary>
public sealed partial class JwksExplorerViewModel : ObservableObject
{
    private readonly ITokenValidationService _tokenValidationService;
    private readonly IJwtService _jwtService;
    private readonly ILogger<JwksExplorerViewModel> _logger;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasResult;

    /// <summary>The key set as formatted JSON.</summary>
    [ObservableProperty]
    private string _rawJson = string.Empty;

    public bool ShowEmptyState => !HasResult && !IsBusy;

    public ObservableCollection<ExplorerKey> Keys { get; } = [];

    public JwksExplorerViewModel(ITokenValidationService tokenValidationService, IJwtService jwtService, ILogger<JwksExplorerViewModel> logger)
    {
        _tokenValidationService = tokenValidationService;
        _jwtService = jwtService;
        _logger = logger;
    }

    public void Reset()
    {
        ErrorMessage = null;
        HasResult = false;
        Keys.Clear();
        RawJson = string.Empty;
    }

    /// <summary>Fetches the key set and highlights the key named by the token's kid, if one is supplied.</summary>
    public async Task LoadAsync(string jwksUri, string rawToken, CancellationToken cancellationToken)
    {
        Reset();
        IsBusy = true;

        try
        {
            var jwks = await _tokenValidationService.FetchJwksAsync(jwksUri, cancellationToken);
            var tokenKid = TryExtractKid(rawToken);

            // Cleared again here in case two loads overlapped.
            Keys.Clear();
            foreach (var key in jwks.Keys)
                Keys.Add(BuildExplorerKey(key, tokenKid));

            using (var document = JsonDocument.Parse(jwks.RawJson))
                RawJson = JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true });

            HasResult = true;

            _logger.LogInformation("JWKS fetched. ProviderUrl={ProviderUrl} KeyCount={KeyCount}", jwksUri, jwks.Keys.Count);
        }
        catch (HttpRequestException ex)
        {
            ErrorMessage = $"Could not fetch the JWKS document. Check the URL and your connection.\n\nDetail: {ex.Message}";
            _logger.LogWarning(ex, "JWKS fetch failed. ProviderUrl={ProviderUrl}", jwksUri);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Unexpected error: {ex.Message}";
            _logger.LogError(ex, "JWKS fetch failed unexpectedly. ProviderUrl={ProviderUrl}", jwksUri);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string? TryExtractKid(string rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return null;

        try
        {
            var info = _jwtService.Decode(rawToken.Trim());
            return info.Header.TryGetValue("kid", out var kidValue)
                ? (kidValue is JsonElement el ? el.GetString() : kidValue?.ToString())
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static ExplorerKey BuildExplorerKey(JsonWebKey key, string? tokenKid)
    {
        var matches = tokenKid is not null && string.Equals(key.KeyId, tokenKid, StringComparison.Ordinal);

        var details = new List<KeyDetail>();
        if (key.KeyType is not null) details.Add(new KeyDetail("Key Type", key.KeyType));
        if (key.Use is not null) details.Add(new KeyDetail("Use", DescribeUse(key.Use)));
        if (key.Algorithm is not null) details.Add(new KeyDetail("Algorithm", key.Algorithm));
        if (key.Curve is not null) details.Add(new KeyDetail("Curve", key.Curve));
        if (key.Modulus is not null) details.Add(new KeyDetail("Modulus (n)", Truncate(key.Modulus, 60)));
        if (key.Exponent is not null) details.Add(new KeyDetail("Exponent (e)", key.Exponent));
        if (key.X is not null) details.Add(new KeyDetail("X", Truncate(key.X, 60)));
        if (key.Y is not null) details.Add(new KeyDetail("Y", Truncate(key.Y, 60)));

        return new ExplorerKey(
            key.KeyId ?? "(no kid)",
            key.KeyType ?? "Unknown",
            matches,
            tokenKid is not null,
            details);
    }

    private static string DescribeUse(string use) => use switch
    {
        "sig" => "Signature verification",
        "enc" => "Encryption",
        _ => use
    };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}

/// <summary>A single labelled field shown for a key.</summary>
public sealed class KeyDetail(string label, string value)
{
    public string Label { get; } = label;
    public string Value { get; } = value;
}

/// <summary>A JWKS key enriched for display, including whether it matches a supplied token's kid.</summary>
public sealed class ExplorerKey(string keyId, string keyType, bool matchesToken, bool hasTokenToCompare, IReadOnlyList<KeyDetail> details)
{
    public string KeyId { get; } = keyId;
    public string KeyType { get; } = keyType;
    public bool MatchesToken { get; } = matchesToken;
    public bool HasTokenToCompare { get; } = hasTokenToCompare;
    public IReadOnlyList<KeyDetail> Details { get; } = details;
}
