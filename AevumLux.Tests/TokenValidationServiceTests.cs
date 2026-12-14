using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using Microsoft.Extensions.Logging.Abstractions;

namespace AevumLux.Tests;

public class TokenValidationServiceTests
{
    private readonly TestTokens _tokens = new();
    private readonly TokenValidationService _service;

    public TokenValidationServiceTests()
    {
        _service = new TokenValidationService(new HttpClient(new FakeJwksHandler(_tokens.Jwks())), NullLogger<TokenValidationService>.Instance);
    }

    private Task<TokenValidationResult> Validate(string token, string issuer = TestTokens.Issuer, string? audience = "api") =>
        _service.ValidateAsync(token, TestTokens.JwksUri, issuer, audience);

    private static ValidationCheck Check(TokenValidationResult result, string name) => result.Checks.Single(c => c.Name == name);

    [Fact]
    public async Task A_correct_token_is_valid()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload()));

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Checks, c => c.Failed);
    }

    [Fact]
    public async Task An_ES256_token_is_valid_and_one_signed_with_another_key_is_not()
    {
        Assert.True((await Validate(_tokens.SignedWithEc(_tokens.Payload()))).IsValid);

        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var forged = await Validate(_tokens.SignedWithEc(_tokens.Payload(), other));
        Assert.True(Check(forged, "Signature").Failed);
    }

    [Fact]
    public async Task A_token_signed_with_another_key_fails_the_signature()
    {
        using var other = System.Security.Cryptography.RSA.Create(2048);

        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(), key: other));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Signature").Failed);
    }

    [Fact]
    public async Task A_changed_payload_fails_the_signature()
    {
        var token = _tokens.SignedWithRsa(_tokens.Payload());
        var tampered = _tokens.WithPayloadReplaced(token, _tokens.Payload(p => p["aud"] = "admin"));

        var result = await Validate(tampered);

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Signature").Failed);
    }

    [Fact]
    public async Task An_unsigned_token_is_refused()
    {
        var result = await Validate(_tokens.Unsigned(_tokens.Payload()));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Signature").Failed);
    }

    [Fact]
    public async Task A_token_signed_with_HMAC_using_the_public_key_is_refused()
    {
        var result = await Validate(_tokens.SignedWithHmacKeyConfusion(_tokens.Payload()));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Signature").Failed);
    }

    [Fact]
    public async Task An_unknown_key_id_is_noted_when_the_signature_still_passes()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(), kid: "not-in-the-jwks"));

        Assert.True(result.IsValid);
        Assert.True(Check(result, "Key ID").NotChecked);
    }

    [Fact]
    public async Task An_unknown_key_id_does_not_let_a_token_signed_with_another_key_through()
    {
        using var other = System.Security.Cryptography.RSA.Create(2048);

        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(), kid: "not-in-the-jwks", key: other));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Signature").Failed);
    }

    [Theory]
    [InlineData(-60, true)]    // expired a minute ago: inside the two minutes of clock difference
    [InlineData(-180, false)]  // expired three minutes ago
    [InlineData(600, true)]    // still valid
    public async Task Expiry_allows_a_small_clock_difference(int secondsFromNow, bool valid)
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["exp"] = _tokens.Now + secondsFromNow)));

        Assert.Equal(valid, Check(result, "Expiry").Passed);
        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public async Task A_token_with_no_exp_fails_the_expiry_check()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p.Remove("exp"))));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Expiry").Failed);
    }

    [Fact]
    public async Task A_token_that_is_not_valid_yet_fails()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["nbf"] = _tokens.Now + 3600)));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Not Before").Failed);
    }

    [Fact]
    public async Task Providers_that_send_exp_as_a_string_or_in_milliseconds_are_read_not_crashed_on()
    {
        var asString = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["exp"] = (_tokens.Now + 600).ToString())));
        var inMilliseconds = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["exp"] = (_tokens.Now + 600) * 1000)));
        var fractional = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["exp"] = _tokens.Now + 600.5)));

        Assert.True(asString.IsValid);
        Assert.True(inMilliseconds.IsValid);
        Assert.True(fractional.IsValid);
    }

    [Fact]
    public async Task The_audience_may_be_one_of_several()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["aud"] = new[] { "other", "api" })));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("API")]   // audiences are case-sensitive
    public async Task A_different_audience_fails(string audience)
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["aud"] = audience)));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Audience").Failed);
    }

    [Fact]
    public async Task A_token_with_no_audience_fails_when_one_is_expected()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p.Remove("aud"))));

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Audience").Failed);
    }

    [Fact]
    public async Task A_different_issuer_fails_and_a_missing_one_fails()
    {
        var other = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["iss"] = "https://evil.test/")));
        var missing = await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p.Remove("iss"))));

        Assert.False(other.IsValid);
        Assert.False(missing.IsValid);
        Assert.True(Check(other, "Issuer").Failed);
        Assert.True(Check(missing, "Issuer").Failed);
    }

    [Fact]
    public async Task A_missing_trailing_slash_on_the_expected_issuer_is_reported()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload()), issuer: "https://idp.test");

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Issuer").Failed);
    }

    [Theory]
    [InlineData("Bearer ")]
    [InlineData("Authorization: Bearer ")]
    [InlineData("  ")]
    public async Task A_token_pasted_with_a_header_prefix_or_spaces_is_still_read(string prefix)
    {
        var result = await Validate(prefix + _tokens.SignedWithRsa(_tokens.Payload()) + "\n");

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("opaque-token-with-no-dots")]
    [InlineData("a.b.c.d.e")]   // an encrypted token (JWE)
    [InlineData("a.b.c")]       // three segments, but not a JWT
    public async Task Something_that_is_not_a_signed_JWT_fails_on_format(string token)
    {
        var result = await Validate(token);

        Assert.False(result.IsValid);
        Assert.True(Check(result, "Token Format").Failed);
    }
}
