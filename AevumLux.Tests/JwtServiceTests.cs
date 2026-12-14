using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;

namespace AevumLux.Tests;

public class JwtServiceTests
{
    private readonly TestTokens _tokens = new();
    private readonly JwtService _service = new();

    private Dictionary<string, object?> Payload(Action<Dictionary<string, object?>>? change = null) => _tokens.Payload(change);

    [Fact]
    public void A_token_is_decoded_into_header_and_payload()
    {
        var info = _service.Decode(_tokens.SignedWithRsa(Payload()));

        Assert.Equal("user-1", info.Payload["sub"]?.ToString());
        Assert.Equal("RS256", info.Header["alg"]?.ToString());
    }

    [Fact]
    public void The_exp_iat_and_nbf_claims_are_read_as_UTC_times()
    {
        var info = _service.Decode(_tokens.SignedWithRsa(Payload(p => p["nbf"] = _tokens.Now - 30)));

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(_tokens.Now + 600).UtcDateTime, info.ExpiresAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(_tokens.Now).UtcDateTime, info.IssuedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(_tokens.Now - 30).UtcDateTime, info.NotBefore);
        Assert.False(info.IsExpired);
    }

    [Fact]
    public void A_token_without_those_claims_has_no_times()
    {
        var info = _service.Decode(_tokens.SignedWithRsa(Payload(p => { p.Remove("exp"); p.Remove("iat"); })));

        Assert.Null(info.ExpiresAt);
        Assert.Null(info.IssuedAt);
        Assert.Null(info.NotBefore);
    }

    [Fact]
    public void A_quoted_token_with_a_Bearer_prefix_is_decoded()
    {
        var token = _tokens.SignedWithRsa(Payload());

        var info = _service.Decode($"\"Bearer {token}\"");

        Assert.Equal("user-1", info.Payload["sub"]?.ToString());
    }

    [Fact]
    public void A_token_with_a_nonce_is_an_ID_token()
    {
        var info = _service.Decode(_tokens.SignedWithRsa(Payload(p => p["nonce"] = "n-0S6_WzA2Mj")));

        Assert.Equal(TokenType.IdToken, info.TokenType);
    }

    [Theory]
    [InlineData("at+jwt", TokenType.AccessToken)]
    [InlineData("application/at+jwt", TokenType.AccessToken)]
    [InlineData("id_token+jwt", TokenType.IdToken)]
    public void The_typ_header_decides_the_token_type_before_any_guessing(string typ, TokenType expected)
    {
        var token = TestTokens.WithHeaderType(_tokens.SignedWithRsa(Payload()), typ);

        Assert.Equal(expected, _service.Decode(token).TokenType);
    }
}
