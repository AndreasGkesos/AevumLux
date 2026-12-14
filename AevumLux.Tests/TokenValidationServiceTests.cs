using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using Microsoft.Extensions.Logging.Abstractions;

namespace AevumLux.Tests;

public class TokenValidationServiceTests : IDisposable
{
    private readonly TestTokens _tokens = new();
    private readonly HttpClient _http;
    private readonly TokenValidationService _service;

    public TokenValidationServiceTests()
    {
        _http = new HttpClient(new FakeJwksHandler(_tokens.Jwks()));
        _service = new TokenValidationService(_http, NullLogger<TokenValidationService>.Instance);
    }

    public void Dispose() => _http.Dispose();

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

    [Fact]
    public async Task A_trailing_slash_difference_is_named_in_both_directions()
    {
        var token = _tokens.SignedWithRsa(_tokens.Payload());   // issuer "https://idp.test/"

        var expectedLacksSlash = Check(await Validate(token, issuer: "https://idp.test"), "Issuer");
        var tokenLacksSlash = Check(await Validate(_tokens.SignedWithRsa(_tokens.Payload(p => p["iss"] = "https://idp.test")), issuer: "https://idp.test/"), "Issuer");
        var unrelated = Check(await Validate(token, issuer: "https://other.test/"), "Issuer");

        Assert.Contains("add the '/'", expectedLacksSlash.FailureReason);
        Assert.Contains("remove the '/'", tokenLacksSlash.FailureReason);
        Assert.DoesNotContain("Hint", unrelated.FailureReason);
    }

    private const string TenantId = "11111111-2222-3333-4444-555555555555";
    private const string EntraTemplate = "https://login.microsoftonline.com/{tenantid}/v2.0";

    private Task<TokenValidationResult> ValidateEntra(Action<Dictionary<string, object?>> change, string issuer = EntraTemplate) =>
        Validate(_tokens.SignedWithRsa(_tokens.Payload(p => { p["iss"] = $"https://login.microsoftonline.com/{TenantId}/v2.0"; p["tid"] = TenantId; change(p); })), issuer);

    [Fact]
    public async Task An_Entra_issuer_template_is_filled_from_the_tid_and_warns_that_any_tenant_passes()
    {
        var result = await ValidateEntra(_ => { });

        var issuer = Check(result, "Issuer");
        Assert.True(issuer.Passed);
        Assert.Contains("accepts any tenant", issuer.Description);
        Assert.Contains(TenantId, issuer.Description);
    }

    [Fact]
    public async Task An_Entra_issuer_template_is_not_filled_when_the_tid_is_not_a_tenant_id()
    {
        var result = await ValidateEntra(p => p["tid"] = "not-a-guid");

        Assert.True(Check(result, "Issuer").Failed);
    }

    [Fact]
    public async Task An_Entra_issuer_template_does_not_hide_a_token_from_another_issuer()
    {
        var result = await ValidateEntra(p => p["iss"] = $"https://evil.test/{TenantId}/v2.0");

        Assert.True(Check(result, "Issuer").Failed);
    }

    [Fact]
    public async Task A_mismatch_on_the_shared_Entra_endpoint_tells_you_to_enter_the_issuer_with_the_template()
    {
        var result = await Validate(_tokens.SignedWithRsa(_tokens.Payload()), issuer: "https://login.microsoftonline.com/common/v2.0");

        Assert.Contains("{tenantid}", Check(result, "Issuer").FailureReason);
    }

    private const string DiscoveryUri = "https://idp.test/.well-known/openid-configuration";

    /// <summary>A service whose provider publishes its discovery document as the function says (an exception for "unreachable").</summary>
    private async Task<ValidationCheck?> KeysSourceAsync(Func<HttpResponseMessage> discovery)
    {
        var http = new FakeHttp(request => request.RequestUri!.ToString() == DiscoveryUri ? discovery() : FakeHttp.Json(_tokens.Jwks()));
        var service = new TokenValidationService(http.Client, NullLogger<TokenValidationService>.Instance);

        var result = await service.ValidateAsync(_tokens.SignedWithRsa(_tokens.Payload()), TestTokens.JwksUri, TestTokens.Issuer, "api");

        return result.Checks.SingleOrDefault(c => c.Name == "Keys source");
    }

    [Fact]
    public async Task The_keys_the_issuer_publishes_are_confirmed()
    {
        var check = await KeysSourceAsync(() => FakeHttp.Json($$"""{"jwks_uri":"{{TestTokens.JwksUri}}"}"""));

        Assert.True(check!.Passed);
    }

    [Fact]
    public async Task Keys_from_somewhere_else_than_the_issuer_publishes_are_warned_about_but_do_not_fail()
    {
        var check = await KeysSourceAsync(() => FakeHttp.Json("""{"jwks_uri":"https://elsewhere.test/keys"}"""));

        Assert.True(check!.NotChecked);
        Assert.Contains("https://elsewhere.test/keys", check.Description);
    }

    [Fact]
    public async Task An_unreadable_discovery_document_leaves_the_keys_source_unchecked_and_the_token_valid()
    {
        var http = new FakeHttp(request => request.RequestUri!.ToString() == DiscoveryUri ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : FakeHttp.Json(_tokens.Jwks()));
        var service = new TokenValidationService(http.Client, NullLogger<TokenValidationService>.Instance);

        var result = await service.ValidateAsync(_tokens.SignedWithRsa(_tokens.Payload()), TestTokens.JwksUri, TestTokens.Issuer, "api");

        Assert.True(result.Checks.Single(c => c.Name == "Keys source").NotChecked);
        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task A_discovery_document_without_a_keys_address_adds_no_note()
    {
        var check = await KeysSourceAsync(() => FakeHttp.Json("""{"issuer":"https://idp.test/"}"""));

        Assert.Null(check);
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
