using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using CoreJsonWebKey = AevumLux.Core.Models.JsonWebKey;
using CoreTokenValidationResult = AevumLux.Core.Models.TokenValidationResult;

namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Validates JWT signatures against a provider's JWKS and checks standard time-based
/// and identity claims (expiry, not-before, issuer, audience).
/// </summary>
public sealed class TokenValidationService : ITokenValidationService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<TokenValidationService> _logger;

    public TokenValidationService(HttpClient httpClient, ILogger<TokenValidationService> logger)
    {
        _httpClient = Guard.AgainstNull(httpClient, nameof(httpClient));
        _logger = Guard.AgainstNull(logger, nameof(logger));
    }

    /// <inheritdoc/>
    public async Task<JwksDocument> FetchJwksAsync(string jwksUri, CancellationToken cancellationToken = default)
    {
        Guard.AgainstNullOrWhiteSpace(jwksUri, nameof(jwksUri));

        var response = await _httpClient.GetAsync(jwksUri, cancellationToken);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<JwksDocument>(json)
            ?? throw new InvalidOperationException("JWKS endpoint returned an empty or unparseable response.");
    }

    /// <inheritdoc/>
    public async Task<CoreTokenValidationResult> ValidateAsync(
        string rawToken,
        string jwksUri,
        string expectedIssuer,
        string? expectedAudience,
        CancellationToken cancellationToken = default)
    {
        Guard.AgainstNullOrWhiteSpace(rawToken, nameof(rawToken));
        Guard.AgainstNullOrWhiteSpace(jwksUri, nameof(jwksUri));
        Guard.AgainstNullOrWhiteSpace(expectedIssuer, nameof(expectedIssuer));

        rawToken = rawToken.Trim();
        var result = new CoreTokenValidationResult();

        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(rawToken))
        {
            result.Checks.Add(Failed("Token Format", "The token is a well-formed JWT.", "The token could not be parsed as a JWT."));
            result.IsValid = false;
            return result;
        }

        var jwks = await FetchJwksAsync(jwksUri, cancellationToken);
        var signingKeys = jwks.Keys.Select(ToSecurityKey).Where(k => k is not null).Select(k => k!).ToList();

        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = signingKeys,
            ValidateIssuer = true,
            ValidIssuer = expectedIssuer,
            ValidateAudience = expectedAudience is not null,
            ValidAudience = expectedAudience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        };

        try
        {
            handler.ValidateToken(rawToken, validationParameters, out var validatedToken);
            var jwt = (JwtSecurityToken)validatedToken;

            result.Checks.Add(Passed("Signature", "The token signature matches a key from the provider's JWKS."));
            result.Checks.Add(Passed("Expiry", "The token has not expired (exp claim)."));
            result.Checks.Add(Passed("Issuer", "The token issuer matches the expected issuer.", jwt.Issuer, expectedIssuer));

            if (expectedAudience is not null)
                result.Checks.Add(Passed("Audience", "The token audience matches the expected audience.", string.Join(", ", jwt.Audiences), expectedAudience));

            result.IsValid = true;
        }
        catch (SecurityTokenSignatureKeyNotFoundException ex)
        {
            // A key that is in the JWKS but could not be loaded is a different problem from a
            // missing one, and sends the user looking in a different place.
            var kid = handler.ReadJwtToken(rawToken).Header.Kid;
            var unusable = jwks.Keys.FirstOrDefault(k => k.KeyId == kid && ToSecurityKey(k) is null);
            var reason = unusable is null
                ? $"No matching key found for this token's kid. {ex.Message}"
                : $"The JWKS has a key for this token's kid, but it can't be used here (kty '{unusable.KeyType}', crv '{unusable.Curve ?? "none"}'). Supported: RSA, and EC with P-256, P-384 or P-521.";
            result.Checks.Add(Failed("Signature", "The token signature matches a key from the provider's JWKS.", reason));
        }
        catch (SecurityTokenInvalidSignatureException ex)
        {
            result.Checks.Add(Failed("Signature", "The token signature matches a key from the provider's JWKS.", ex.Message));
        }
        catch (SecurityTokenExpiredException ex)
        {
            result.Checks.Add(Failed("Expiry", "The token has not expired (exp claim).", ex.Message));
        }
        catch (SecurityTokenNotYetValidException ex)
        {
            result.Checks.Add(Failed("Not Before", "The token is not used before its nbf claim.", ex.Message));
        }
        catch (SecurityTokenInvalidIssuerException ex)
        {
            result.Checks.Add(Failed("Issuer", "The token issuer matches the expected issuer.", ex.Message + TrailingSlashHint(rawToken, expectedIssuer, handler), expectedIssuer: expectedIssuer));
        }
        catch (SecurityTokenInvalidAudienceException ex)
        {
            result.Checks.Add(Failed("Audience", "The token audience matches the expected audience.", ex.Message, expectedIssuer: expectedAudience));
        }
        catch (SecurityTokenException ex)
        {
            result.Checks.Add(Failed("Token Validation", "The token passes all cryptographic and claims checks.", ex.Message));
        }

        result.IsValid = result.Checks.All(c => c.Passed);

        return result;
    }

    private static SecurityKey? ToSecurityKey(CoreJsonWebKey key)
    {
        try
        {
            return key.KeyType switch
            {
                "RSA" when key.Modulus is not null && key.Exponent is not null => new RsaSecurityKey(new System.Security.Cryptography.RSAParameters
                {
                    Modulus = Base64UrlDecode(key.Modulus),
                    Exponent = Base64UrlDecode(key.Exponent),
                })
                { KeyId = key.KeyId },
                "EC" when key.X is not null && key.Y is not null && ToCurve(key.Curve) is { } curve => new ECDsaSecurityKey(
                    System.Security.Cryptography.ECDsa.Create(new System.Security.Cryptography.ECParameters
                    {
                        Curve = curve,
                        Q = new System.Security.Cryptography.ECPoint { X = Base64UrlDecode(key.X), Y = Base64UrlDecode(key.Y) },
                    }))
                { KeyId = key.KeyId },
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static System.Security.Cryptography.ECCurve? ToCurve(string? name) => name switch
    {
        "P-256" => System.Security.Cryptography.ECCurve.NamedCurves.nistP256,
        "P-384" => System.Security.Cryptography.ECCurve.NamedCurves.nistP384,
        "P-521" => System.Security.Cryptography.ECCurve.NamedCurves.nistP521,
        _ => null,
    };

    private static byte[] Base64UrlDecode(string input)
    {
        var base64 = input.Replace('-', '+').Replace('_', '/');
        var padding = (base64.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Convert.FromBase64String(base64 + padding);
    }

    private static ValidationCheck Passed(string name, string description, string? actual = null, string? expected = null) => new()
    {
        Name = name,
        Passed = true,
        Description = description,
        ActualValue = actual,
        ExpectedValue = expected,
    };

    /// <summary>
    /// Issuer comparison is an exact string match (as a real API would do it). When the token's
    /// issuer and the expected one differ only by a trailing slash — the most common cause of an
    /// otherwise baffling mismatch — say so explicitly.
    /// </summary>
    private static string TrailingSlashHint(string rawToken, string expectedIssuer, JwtSecurityTokenHandler handler)
    {
        var tokenIssuer = handler.ReadJwtToken(rawToken).Issuer;
        if (string.IsNullOrEmpty(tokenIssuer) ||
            !string.Equals(tokenIssuer.TrimEnd('/'), expectedIssuer.TrimEnd('/'), StringComparison.Ordinal))
            return string.Empty;

        return tokenIssuer.EndsWith('/')
            ? " Hint: the token's issuer ends with a trailing '/' but the expected issuer doesn't — add the '/' to match exactly."
            : " Hint: the expected issuer ends with a trailing '/' but the token's issuer doesn't — remove the '/' to match exactly.";
    }

    private static ValidationCheck Failed(string name, string description, string reason, string? expectedIssuer = null) => new()
    {
        Name = name,
        Passed = false,
        Description = description,
        FailureReason = reason,
        ExpectedValue = expectedIssuer,
    };
}
