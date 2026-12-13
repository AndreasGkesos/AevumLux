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
        var document = JsonSerializer.Deserialize<JwksDocument>(json)
            ?? throw new InvalidOperationException("JWKS endpoint returned an empty or unparseable response.");
        document.RawJson = json;
        return document;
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

        rawToken = TokenShape.Clean(rawToken);
        var result = new CoreTokenValidationResult();

        var handler = new JwtSecurityTokenHandler();
        var problem = TokenShape.Problem(rawToken);
        if (problem is not null || !handler.CanReadToken(rawToken))
        {
            result.Checks.Add(Failed("Token Format", "The token is a well-formed JWT.", problem ?? "The token could not be parsed as a JWT."));
            result.IsValid = false;
            return result;
        }

        var jwks = await FetchJwksAsync(jwksUri, cancellationToken);
        var signingKeys = jwks.Keys.Select(ToSecurityKey).Where(k => k is not null).Select(k => k!).ToList();

        // Each property is checked on its own, so one failure does not hide the others.
        JwtSecurityToken jwt;
        try
        {
            jwt = handler.ReadJwtToken(rawToken);
        }
        catch (ArgumentException ex)
        {
            result.Checks.Add(Failed("Token Format", "The token is a well-formed JWT.", ex.Message));
            result.IsValid = false;
            return result;
        }

        result.Checks.Add(CheckSignature(handler, rawToken, jwt, jwks, signingKeys));

        var skew = TimeSpan.FromMinutes(2);
        var now = DateTime.UtcNow;
        AddTimeChecks(result, jwt, skew, now);

        var kidNote = CheckKeyId(jwt, jwks, result.Checks[0]);
        if (kidNote is not null)
            result.Checks.Add(kidNote);

        const string issuer = "The token issuer matches the expected issuer.";
        // Microsoft Entra's shared endpoints publish "{tenantid}" for the client to fill from the token.
        var tenant = jwt.Claims.FirstOrDefault(c => c.Type == "tid")?.Value;
        var isTemplate = expectedIssuer.Contains("{tenantid}") && Guid.TryParse(tenant, out _);
        if (isTemplate)
            expectedIssuer = expectedIssuer.Replace("{tenantid}", tenant);

        if (string.Equals(jwt.Issuer, expectedIssuer, StringComparison.Ordinal))
            result.Checks.Add(Passed("Issuer", isTemplate ? $"{issuer} {{tenantid}} was filled from the token's tid ({tenant}), which accepts any tenant: your app should also check that this tenant is one you allow." : issuer, jwt.Issuer, expectedIssuer));
        else
            result.Checks.Add(Failed("Issuer", issuer, $"The token's issuer is '{jwt.Issuer}'." + TrailingSlashHint(rawToken, expectedIssuer, handler), expectedIssuer: expectedIssuer));

        var keysNote = await CheckKeysBelongToIssuerAsync(expectedIssuer, jwksUri, cancellationToken);
        if (keysNote is not null)
            result.Checks.Add(keysNote);

        if (expectedAudience is not null)
        {
            const string audience = "The token audience matches the expected audience.";
            var audiences = string.Join(", ", jwt.Audiences);
            if (jwt.Audiences.Contains(expectedAudience))
                result.Checks.Add(Passed("Audience", audience, audiences, expectedAudience));
            else
                result.Checks.Add(Failed("Audience", audience, $"The token's audience is '{audiences}'.", expectedIssuer: expectedAudience));
        }
        else
        {
            var found = jwt.Audiences.Any() ? $"This token's aud is '{string.Join(", ", jwt.Audiences)}'." : "This token has no aud claim.";
            result.Checks.Add(new ValidationCheck
            {
                Name = "Audience",
                NotChecked = true,
                Description = $"Not checked, because no expected audience was entered. {found} An API must reject tokens meant for someone else, so check this in your own code.",
            });
        }

        // An ID token and an access token give azp different meanings, and a token doesn't reliably
        // say which it is, so a mismatch is pointed out instead of failed.
        var authorizedParty = jwt.Claims.FirstOrDefault(c => c.Type == "azp")?.Value;
        if (expectedAudience is not null && authorizedParty is not null && authorizedParty != expectedAudience)
        {
            result.Checks.Add(new ValidationCheck
            {
                Name = "Authorized party",
                NotChecked = true,
                Description = $"This token's azp is '{authorizedParty}', not '{expectedAudience}'. In an ID token azp must be your client ID, so reject it. In an access token azp names the client that asked for it, which is normal.",
            });
        }

        result.IsValid = !result.Checks.Any(c => c.Failed);

        return result;
    }

    /// <summary>Raw exp or nbf as text, so a number in milliseconds or a string cannot make the check throw.</summary>
    private static DateTime? ReadTime(JwtSecurityToken jwt, string claim, out bool inMilliseconds, out bool unreadable)
    {
        inMilliseconds = false;
        unreadable = false;
        if (!jwt.Payload.TryGetValue(claim, out var raw) || raw is null)
            return null;
        var text = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        var time = LooseNumbers.TryReadTimestamp(text, out inMilliseconds);
        unreadable = time is null;
        return time;
    }

    private static void AddTimeChecks(CoreTokenValidationResult result, JwtSecurityToken jwt, TimeSpan skew, DateTime now)
    {
        const string expiry = "The token has not expired (exp claim).";
        var exp = ReadTime(jwt, "exp", out var expMs, out var expBad);
        var msNote = " The exp claim is in milliseconds, but it should be in seconds.";
        if (expBad)
            result.Checks.Add(Failed("Expiry", expiry, "The exp claim is not a readable timestamp."));
        else if (exp is null)
            result.Checks.Add(Failed("Expiry", expiry, "The token has no exp claim."));
        else if (exp.Value + skew < now)
            result.Checks.Add(Failed("Expiry", expiry, $"The token expired at {exp.Value:u}, {Describe(now - exp.Value)} ago (a clock difference of up to {(int)skew.TotalMinutes} minutes is allowed).{(expMs ? msNote : "")}"));
        else
            result.Checks.Add(Passed("Expiry", $"{expiry} It expires at {exp.Value:u}, {(exp.Value < now ? $"{Describe(now - exp.Value)} ago, still inside" : $"in {Describe(exp.Value - now)}, with")} the {(int)skew.TotalMinutes} minute clock difference allowed.{(expMs ? msNote : "")}"));

        var nbf = ReadTime(jwt, "nbf", out _, out var nbfBad);
        if (nbfBad)
            result.Checks.Add(Failed("Not Before", "The token is not used before its nbf claim.", "The nbf claim is not a readable timestamp."));
        else if (nbf is not null && nbf.Value - skew > now)
            result.Checks.Add(Failed("Not Before", "The token is not used before its nbf claim.", $"The token is not valid before {nbf.Value:u}, in {Describe(nbf.Value - now)}."));
    }

    private static string Describe(TimeSpan span)
    {
        span = span.Duration();
        if (span.TotalSeconds < 90) return $"{(int)span.TotalSeconds} seconds";
        if (span.TotalMinutes < 90) return $"{(int)Math.Round(span.TotalMinutes)} minutes";
        if (span.TotalHours < 48) return $"{span.TotalHours:0.#} hours";
        return $"{(int)span.TotalDays} days";
    }

    /// <summary>A signature can pass although the token's kid names no key in the list (the key was found by trying them all). Say so.</summary>
    private static ValidationCheck? CheckKeyId(JwtSecurityToken jwt, JwksDocument jwks, ValidationCheck signature)
    {
        var kid = jwt.Header.Kid;
        if (!signature.Passed || string.IsNullOrEmpty(kid) || jwks.Keys.Any(k => k.KeyId == kid))
            return null;
        return new ValidationCheck
        {
            Name = "Key ID",
            NotChecked = true,
            Description = $"The signature passed, but the token's kid '{kid}' is not in the keys list. The signature matched a key without that name. Check that the keys address is the right one and that the provider has not changed its key ids.",
        };
    }

    /// <summary>
    /// The signature is checked against whatever keys address was typed. If that is not the keys
    /// address the issuer itself publishes, a token can pass without the issuer ever having signed it.
    /// Only a note, never a failure: a provider's keys can legitimately live elsewhere.
    /// </summary>
    private async Task<ValidationCheck?> CheckKeysBelongToIssuerAsync(string issuer, string jwksUri, CancellationToken cancellationToken)
    {
        const string name = "Keys source";
        string? published;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var address = issuer.TrimEnd('/') + "/.well-known/openid-configuration";
            var json = await _httpClient.GetStringAsync(address, timeout.Token);
            using var document = JsonDocument.Parse(json);
            published = document.RootElement.TryGetProperty("jwks_uri", out var uri) ? uri.GetString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return new ValidationCheck
            {
                Name = name,
                NotChecked = true,
                Description = "Not checked: the issuer's discovery document could not be read, so there is no way to tell whether these keys belong to it. Make sure the keys address is the one this issuer publishes.",
            };
        }

        if (string.IsNullOrWhiteSpace(published))
            return null;

        if (string.Equals(published.TrimEnd('/'), jwksUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return Passed(name, "The keys address is the one the issuer publishes in its discovery document.");

        return new ValidationCheck
        {
            Name = name,
            NotChecked = true,
            Description = $"Warning: the issuer publishes its keys at '{published}', but the signature was checked against '{jwksUri}'. A token signed by someone else's keys would pass this check. Use the issuer's own keys address unless you know why it differs.",
        };
    }

    private ValidationCheck CheckSignature(JwtSecurityTokenHandler handler, string rawToken, JwtSecurityToken jwt, JwksDocument jwks, List<SecurityKey> signingKeys)
    {
        const string description = "The token signature matches a key from the provider's JWKS.";
        var parameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = signingKeys,
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false,
            RequireExpirationTime = false,
        };

        try
        {
            handler.ValidateToken(rawToken, parameters, out _);
            return Passed("Signature", description);
        }
        catch (SecurityTokenSignatureKeyNotFoundException ex)
        {
            // A key that is in the JWKS but could not be loaded is a different problem from a
            // missing one, and sends the user looking in a different place.
            var unusable = jwks.Keys.FirstOrDefault(k => k.KeyId == jwt.Header.Kid && ToSecurityKey(k) is null);
            var reason = unusable is null
                ? $"No matching key found for this token's kid. {ex.Message}"
                : $"The JWKS has a key for this token's kid, but it can't be used here (kty '{unusable.KeyType}', crv '{unusable.Curve ?? "none"}'). Supported: RSA, and EC with P-256, P-384 or P-521.";
            return Failed("Signature", description, reason);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return Failed("Signature", description, ex.Message);
        }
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
        if (expectedIssuer.Contains("login.microsoftonline.com/common") || expectedIssuer.Contains("login.microsoftonline.com/organizations"))
            return " Hint: for Microsoft Entra's shared endpoints, enter the issuer exactly as the discovery document shows it, with {tenantid} in it.";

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
