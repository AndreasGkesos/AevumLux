using System.Text.Json;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Fetches OIDC discovery documents by appending the well-known path to the issuer URL
/// and deserialising the response.
/// </summary>
public sealed class DiscoveryService : IDiscoveryService
{
    private const string WellKnownSuffix = "/.well-known/openid-configuration";

    private readonly HttpClient _httpClient;
    private readonly ILogger<DiscoveryService> _logger;

    public DiscoveryService(HttpClient httpClient, ILogger<DiscoveryService> logger)
    {
        _httpClient = Guard.AgainstNull(httpClient, nameof(httpClient));
        _logger = Guard.AgainstNull(logger, nameof(logger));
    }

    /// <inheritdoc/>
    public async Task<DiscoveryDocument> FetchDiscoveryDocumentAsync(
        string issuerUrl,
        CancellationToken cancellationToken = default)
    {
        Guard.AgainstNullOrWhiteSpace(issuerUrl, nameof(issuerUrl));

        if (!Uri.TryCreate(issuerUrl.Trim(), UriKind.Absolute, out var issuerUri) || issuerUri.Scheme is not ("https" or "http"))
            throw new HttpRequestException($"'{issuerUrl.Trim()}' is not a full address. Start the issuer with https://, for example https://login.example.com (http:// is fine for a server on this computer).");

        var discoveryUrl = BuildDiscoveryUrl(issuerUrl);
        _logger.LogInformation("Fetching discovery document from {Url}", discoveryUrl);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.GetAsync(discoveryUrl, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null && IsLocal(discoveryUrl))
        {
            throw new HttpRequestException($"{ex.Message} Is your identity server running? Start it in its terminal with dotnet run.", ex);
        }

        if (!response.IsSuccessStatusCode)
            throw NoDocument(discoveryUrl, $"HTTP {(int)response.StatusCode}", response.StatusCode);

        var rawJson = await response.Content.ReadAsStringAsync(cancellationToken);

        DiscoveryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<DiscoveryDocument>(rawJson);
        }
        catch (JsonException)
        {
            document = null;
        }

        if (document is null)
            throw NoDocument(discoveryUrl, "the answer isn't a discovery document", response.StatusCode);

        document.RawJson = rawJson;
        document.FetchedAt = DateTime.UtcNow;

        _logger.LogInformation("Discovery document fetched successfully for issuer {Issuer}", document.Issuer);
        return document;
    }

    private static bool IsLocal(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback;

    private static HttpRequestException NoDocument(string url, string reason, System.Net.HttpStatusCode status) => new(
        $"No discovery document at {url} ({reason}). Check the Issuer URL. It often has a path: " +
        "Keycloak https://host/realms/{realm}, Microsoft Entra https://login.microsoftonline.com/{tenant-id}/v2.0, " +
        "Okta's default server https://{domain}/oauth2/default.",
        null,
        status);

    private static string BuildDiscoveryUrl(string issuerUrl)
    {
        var trimmed = issuerUrl.TrimEnd('/');
        return trimmed.EndsWith(WellKnownSuffix, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + WellKnownSuffix;
    }
}
