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
        issuerUrl = issuerUrl.Trim();   // spaces or a line break often come along with a pasted address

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
            throw new HttpRequestException($"{ex.Message} Is your identity server running? For the bundled test server, start it in Settings; for your own, start it in its terminal (for example with dotnet run).", ex);
        }

        // Some servers only publish the OAuth 2.0 metadata of RFC 8414, at a different address.
        var usedUrl = discoveryUrl;
        if (!response.IsSuccessStatusCode && Rfc8414Url(issuerUrl) is { } fallbackUrl)
        {
            try
            {
                var fallback = await _httpClient.GetAsync(fallbackUrl, cancellationToken);
                if (fallback.IsSuccessStatusCode)
                {
                    response = fallback;
                    usedUrl = fallbackUrl;
                }
            }
            catch (HttpRequestException)
            {
                // The first answer is the one to report.
            }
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
            throw NoDocument(usedUrl, "the answer isn't a discovery document", response.StatusCode);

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

    /// <summary>RFC 8414 puts the well-known part between the host and the issuer's path.</summary>
    private static string? Rfc8414Url(string issuerUrl)
    {
        if (!Uri.TryCreate(issuerUrl.Trim(), UriKind.Absolute, out var uri))
            return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Contains("/.well-known/", StringComparison.OrdinalIgnoreCase))
            return null;
        return $"{uri.GetLeftPart(UriPartial.Authority)}/.well-known/oauth-authorization-server{path}";
    }

    internal static string BuildDiscoveryUrl(string issuerUrl)
    {
        var trimmed = issuerUrl.TrimEnd('/');
        return trimmed.EndsWith(WellKnownSuffix, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + WellKnownSuffix;
    }
}
