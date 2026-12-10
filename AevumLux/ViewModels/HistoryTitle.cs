using AevumLux.Core.Models;

namespace AevumLux.ViewModels;

/// <summary>Short, readable Session History titles for token-based entries.</summary>
internal static class HistoryTitle
{
    /// <summary>
    /// "subject @ issuer" — raw tokens all start with the same characters, so a prefix of one
    /// tells entries apart poorly.
    /// </summary>
    public static string ForToken(JwtTokenInfo info)
    {
        var subject = info.Payload.TryGetValue("sub", out var sub) ? sub?.ToString() : null;
        var issuer = info.Payload.TryGetValue("iss", out var iss) ? iss?.ToString() : null;

        return $"{subject ?? "(no sub)"} @ {issuer ?? "(no iss)"}";
    }
}
