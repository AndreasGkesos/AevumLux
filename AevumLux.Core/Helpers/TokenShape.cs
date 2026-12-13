namespace AevumLux.Core.Helpers;

/// <summary>Says why a token that isn't a signed JWT can't be read, from its number of segments.</summary>
public static class TokenShape
{
    /// <summary>
    /// What was pasted, reduced to the token: no spaces or line breaks around it, no quotes, and no
    /// "Bearer " (or "Authorization: Bearer ") copied from a request header.
    /// </summary>
    public static string Clean(string? pasted)
    {
        var text = (pasted ?? string.Empty).Trim().Trim('"', '\'', '\u201C', '\u201D', '`').Trim();
        if (text.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
            text = text["Authorization:".Length..].Trim().Trim('"', '\'', '\u201C', '\u201D', '`').Trim();
        if (text.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            text = text["Bearer ".Length..].Trim();
        return text.Trim().Trim('"', '\'', '\u201C', '\u201D', '`').Trim();
    }

    /// <summary>Null for a token with the three segments of a signed JWT.</summary>
    public static string? Problem(string rawToken) => rawToken.Trim().Split('.').Length switch
    {
        3 => null,
        5 => "This is an encrypted token (JWE, five segments). Only whoever it was made for holds the key, so it can't be read here. " +
             "If it is an access token, leave it to the API. To learn about the signed-in user, use the ID token.",
        1 => "This isn't a JWT. If your provider issued it, it is an opaque token: a reference only the provider understands, with nothing to decode. " +
             "An API checks one by asking the provider (Token Actions, introspection). Some providers issue opaque access tokens unless you ask for your API: " +
             "Google does, and Auth0 does without an audience parameter.",
        var count => $"A signed JWT has three segments separated by dots, and this has {count}. Check that the whole token was copied, and nothing around it.",
    };
}
