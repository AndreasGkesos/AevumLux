using AevumLux.Core.Models;

namespace AevumLux.ViewModels;

/// <summary>
/// Providers do not name the permissions in a token alike. An API written for "scope" sees none in a
/// token that carries "scp", "permissions" or only "roles". This says so, since every other check passes.
/// </summary>
internal static class PermissionClaimNotice
{
    /// <summary>A short explanation when permissions travel somewhere other than "scope"; otherwise empty.</summary>
    public static string For(JwtTokenInfo info)
    {
        var payload = info.Payload;
        if (payload.ContainsKey("scope"))
            return string.Empty;

        if (payload.ContainsKey("scp"))
            return "This token has no \"scope\" claim. Its permissions are in \"scp\", which is how Microsoft Entra and Okta name them. An API that reads only \"scope\" would find none and reject a valid token, so read \"scp\" as well.";

        if (payload.ContainsKey("permissions"))
            return "This token has no \"scope\" claim. Its permissions are in \"permissions\", which is how Auth0 names them when role-based access is on. An API that reads only \"scope\" would find none and reject a valid token, so read \"permissions\" as well.";

        if (payload.ContainsKey("roles"))
            return "This token has \"roles\" but no \"scope\" claim. Roles are assigned to a user or app and are not the same as scopes. An API that checks \"scope\" would find nothing here.";

        return string.Empty;
    }
}
