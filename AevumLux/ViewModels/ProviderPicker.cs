using AevumLux.Core.Models;
using AevumLux.Core.Repositories.Interfaces;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.ViewModels;

/// <summary>
/// Shared helper behind every "pick a saved provider" dropdown (Discovery Explorer, Token Validator,
/// Token Validator, Flow Simulator). Picking a provider only autofills editable fields — it is a
/// convenience, never the only way to fill them in.
/// </summary>
public sealed class ProviderPicker
{
    private readonly IProviderRepository _providerRepository;
    private readonly IDiscoveryService _discoveryService;
    private readonly ITestIdpProcessService _testIdp;

    public ProviderPicker(IProviderRepository providerRepository, IDiscoveryService discoveryService, ITestIdpProcessService testIdp)
    {
        _providerRepository = providerRepository;
        _discoveryService = discoveryService;
        _testIdp = testIdp;
    }

    /// <summary>
    /// Returns the dropdown entries: a leading null ("type your own"), then the user's own providers
    /// sorted by name, then either the bundled test IdP as a single entry (explorer pages, which only
    /// care about the issuer/JWKS — every scenario shares one IdP) or the individual scenario
    /// providers (Flow Simulator, where each has its own client ID, secret and scopes).
    /// </summary>
    public async Task<IReadOnlyList<OidcProvider?>> LoadAsync(bool includeScenarios = false)
    {
        var all = await _providerRepository.GetAllAsync();
        var result = new List<OidcProvider?> { null };
        result.AddRange(all.Where(p => p.Source == ProviderSource.Manual).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));

        if (includeScenarios)
            result.AddRange(all.Where(p => p.Source == ProviderSource.Scenario).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        else
            result.Add(new OidcProvider
            {
                Id = "builtin-test-idp",
                Name = "AevumLux Test IdP (local)",
                // The test IdP (OpenIddict) issues tokens with a trailing slash in "iss", and the
                // validator compares the issuer exactly — so match what the tokens actually carry.
                IssuerUrl = _testIdp.LocalUrl.TrimEnd('/') + "/",
            });

        return result;
    }

    /// <summary>
    /// The issuer and keys address to fill in for a provider. The issuer is the one the provider's own
    /// discovery document gives (tokens carry exactly that, trailing slash included); the saved
    /// address is only used when discovery can't be read and a keys address is saved.
    /// </summary>
    public async Task<(string Issuer, string JwksUri)> ResolveAsync(OidcProvider provider, CancellationToken cancellationToken = default)
    {
        DiscoveryDocument? doc = null;
        try
        {
            doc = await _discoveryService.FetchDiscoveryDocumentAsync(provider.IssuerUrl, cancellationToken);
        }
        catch (HttpRequestException) when (!string.IsNullOrWhiteSpace(provider.JwksUri))
        {
            // The saved keys address is enough to go on.
        }

        var issuer = !string.IsNullOrWhiteSpace(doc?.Issuer) ? doc!.Issuer : provider.IssuerUrl;
        var jwks = !string.IsNullOrWhiteSpace(provider.JwksUri) ? provider.JwksUri : doc?.JwksUri;
        return string.IsNullOrWhiteSpace(jwks)
            ? throw new InvalidOperationException("The provider's discovery document has no jwks_uri.")
            : (issuer, jwks);
    }

    /// <summary>
    /// Returns the provider's JWKS URI, falling back to the one in its discovery document when the
    /// saved provider doesn't store one. Throws if neither source yields a value.
    /// </summary>
    public async Task<string> ResolveJwksUriAsync(OidcProvider provider, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(provider.JwksUri))
            return provider.JwksUri;

        var doc = await _discoveryService.FetchDiscoveryDocumentAsync(provider.IssuerUrl, cancellationToken);
        return !string.IsNullOrWhiteSpace(doc.JwksUri)
            ? doc.JwksUri
            : throw new InvalidOperationException("The provider's discovery document has no jwks_uri.");
    }
}
