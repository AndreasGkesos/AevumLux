using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AevumLux.Tests;

/// <summary>Builds signed test tokens, and the JWKS that verifies them. Nothing here touches the network.</summary>
public sealed class TestTokens
{
    public const string Issuer = "https://idp.test/";
    public const string JwksUri = "https://idp.test/jwks";

    public RSA Rsa { get; } = RSA.Create(2048);
    public ECDsa Ec { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public long Now { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>The provider's public keys: an RSA key "k1" and an EC key "e1".</summary>
    public string Jwks()
    {
        var rsa = Rsa.ExportParameters(false);
        var ec = Ec.ExportParameters(false);
        return JsonSerializer.Serialize(new
        {
            keys = new object[]
            {
                new { kty = "RSA", kid = "k1", use = "sig", alg = "RS256", n = Base64(rsa.Modulus!), e = Base64(rsa.Exponent!) },
                new { kty = "EC", kid = "e1", use = "sig", crv = "P-256", x = Base64(ec.Q.X!), y = Base64(ec.Q.Y!) },
            },
        });
    }

    /// <summary>A normal payload: right issuer, audience "api", valid for ten minutes. Override or remove claims by key.</summary>
    public Dictionary<string, object?> Payload(Action<Dictionary<string, object?>>? change = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["iss"] = Issuer,
            ["sub"] = "user-1",
            ["aud"] = "api",
            ["iat"] = Now,
            ["exp"] = Now + 600,
        };
        change?.Invoke(payload);
        return payload;
    }

    public string SignedWithRsa(Dictionary<string, object?> payload, string? kid = "k1", RSA? key = null)
    {
        var header = Header("RS256", kid);
        return Build(header, payload, data => (key ?? Rsa).SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public string SignedWithEc(Dictionary<string, object?> payload, ECDsa? key = null) =>
        Build(Header("ES256", "e1"), payload, data => (key ?? Ec).SignData(data, HashAlgorithmName.SHA256));

    /// <summary>Signed with HMAC, using the RSA public modulus as the secret: the classic key-confusion attack.</summary>
    public string SignedWithHmacKeyConfusion(Dictionary<string, object?> payload) =>
        Build(Header("HS256", "k1"), payload, data => new HMACSHA256(Rsa.ExportParameters(false).Modulus!).ComputeHash(data));

    public string Unsigned(Dictionary<string, object?> payload) => Build(Header("none", null), payload, null);

    /// <summary>The same token with the payload swapped after signing.</summary>
    public string WithPayloadReplaced(string token, Dictionary<string, object?> payload)
    {
        var parts = token.Split('.');
        return $"{parts[0]}.{Base64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)))}.{parts[2]}";
    }

    /// <summary>The same token with a different "typ" in its header. Decoding does not check the signature, so it need not be re-signed.</summary>
    public static string WithHeaderType(string token, string typ)
    {
        var parts = token.Split('.');
        var header = JsonSerializer.Deserialize<Dictionary<string, object?>>(Encoding.UTF8.GetString(FromBase64(parts[0])))!;
        header["typ"] = typ;
        return $"{Base64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header)))}.{parts[1]}.{parts[2]}";
    }

    private static byte[] FromBase64(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + (4 - text.Length % 4) % 4, '='));

    private static Dictionary<string, object?> Header(string alg, string? kid)
    {
        var header = new Dictionary<string, object?> { ["alg"] = alg, ["typ"] = "JWT" };
        if (kid is not null)
            header["kid"] = kid;
        return header;
    }

    private static string Build(Dictionary<string, object?> header, Dictionary<string, object?> payload, Func<byte[], byte[]>? sign)
    {
        var signingInput = Base64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header))) + "." +
                           Base64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)));
        var signature = sign is null ? "" : Base64(sign(Encoding.ASCII.GetBytes(signingInput)));
        return signingInput + "." + signature;
    }

    public static string Base64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Answers the JWKS request with a fixed document.</summary>
public sealed class FakeJwksHandler(string jwks) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage { Content = new StringContent(jwks) });
}
