using AevumLux.Core.Models;

namespace AevumLux.ViewModels;

/// <summary>
/// Decoding never verifies a signature. This flags the cases where the signature segment is
/// visibly broken, so a successful decode isn't mistaken for a good token.
/// </summary>
internal static class SignatureNotice
{
    /// <summary>
    /// Returns a warning when the signature is missing or isn't valid Base64url, otherwise empty.
    /// A well-formed signature can still be wrong — only Token Validator can tell.
    /// </summary>
    public static string For(JwtTokenInfo info)
    {
        var signature = info.SignatureBase64;

        if (signature.Length == 0)
            return "This token has no signature. Don't trust its contents.";

        var wellFormed = signature.Length % 4 != 1 &&
            signature.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        return wellFormed
            ? string.Empty
            : "The signature isn't valid Base64url — the token looks truncated or corrupted.";
    }
}
