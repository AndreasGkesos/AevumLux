using System.Text.Json;
using AevumLux.Core.Helpers;

namespace AevumLux.Tests;

public class LooseNumbersTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Theory]
    [InlineData("5", 5)]
    [InlineData("\"5\"", 5)]
    [InlineData("5.0", 5)]
    [InlineData("4.2", 5)]      // rounded up to whole seconds
    public void Seconds_are_read_from_numbers_and_strings(string json, int expected)
    {
        Assert.True(LooseNumbers.TryReadSeconds(Json(json), out var seconds));
        Assert.Equal(expected, seconds);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("\"soon\"")]
    [InlineData("true")]
    [InlineData("null")]
    public void Seconds_are_refused_for_zero_negative_and_non_numbers(string json) =>
        Assert.False(LooseNumbers.TryReadSeconds(Json(json), out _));

    [Fact]
    public void A_timestamp_in_seconds_is_read_as_is()
    {
        var time = LooseNumbers.TryReadTimestamp("1700000000", out var inMilliseconds);

        Assert.Equal(new DateTime(2023, 11, 14, 22, 13, 20, DateTimeKind.Utc), time);
        Assert.False(inMilliseconds);
    }

    [Fact]
    public void A_timestamp_too_large_for_seconds_is_read_as_milliseconds()
    {
        var time = LooseNumbers.TryReadTimestamp("1700000000000", out var inMilliseconds);

        Assert.Equal(new DateTime(2023, 11, 14, 22, 13, 20, DateTimeKind.Utc), time);
        Assert.True(inMilliseconds);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("1e30")]
    public void A_timestamp_that_is_not_a_time_is_refused(string text) =>
        Assert.Null(LooseNumbers.TryReadTimestamp(text, out _));
}

public class TokenShapeTests
{
    [Theory]
    [InlineData("abc.def.ghi", "abc.def.ghi")]
    [InlineData("  abc.def.ghi \n", "abc.def.ghi")]
    [InlineData("\"abc.def.ghi\"", "abc.def.ghi")]
    [InlineData("\u201Cabc.def.ghi\u201D", "abc.def.ghi")]
    [InlineData("Bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("Authorization: Bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("\"Bearer abc.def.ghi\"", "abc.def.ghi")]
    [InlineData("Authorization: \"Bearer abc.def.ghi\"", "abc.def.ghi")]
    public void Clean_reduces_what_was_pasted_to_the_token(string pasted, string expected) =>
        Assert.Equal(expected, TokenShape.Clean(pasted));

    [Fact]
    public void Clean_of_nothing_is_empty() => Assert.Equal("", TokenShape.Clean(null));

    [Theory]
    [InlineData("a.b.c", false)]
    [InlineData("a.b.c.d.e", true)]   // JWE
    [InlineData("opaque", true)]
    [InlineData("a.b", true)]
    public void Problem_is_set_unless_there_are_three_segments(string token, bool hasProblem) =>
        Assert.Equal(hasProblem, TokenShape.Problem(token) is not null);
}
