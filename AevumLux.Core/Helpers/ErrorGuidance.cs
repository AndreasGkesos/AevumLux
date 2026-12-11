namespace AevumLux.Core.Helpers;

/// <summary>
/// Likely causes and what to do for the standard OAuth and OpenID Connect error codes. Worded for
/// any provider, because the same card is shown for the bundled test IdP and a real one.
/// </summary>
public static class ErrorGuidance
{
    private const string ReadReason = "Read the provider's own description in the response, then compare these values with the app registration at your provider.";

    /// <param name="errorCode">The "error" value the provider returned.</param>
    /// <param name="grantType">The grant_type of the token request, or null for an error from a redirect.</param>
    public static (List<string> Causes, string Fix) For(string errorCode, string? grantType = null) => errorCode switch
    {
        "invalid_client" => (
            ["Wrong client ID or client secret, or an expired secret",
             "A secret is missing for a confidential client, or was sent for a public one",
             "The secret was sent in the body but the provider wants it in an Authorization header, or the other way round"],
            "Check the client ID and secret, whether the client is public or confidential, and the header option."),

        "invalid_grant" => (InvalidGrantCauses(grantType), InvalidGrantFix(grantType)),

        "invalid_scope" when grantType == "refresh_token" => (
            ["The scope wasn't granted at sign-in: a refresh can ask for fewer scopes, never more",
             "A scope is misspelled or doesn't exist at this provider"],
            "Ask only for scopes the sign-in granted, or sign in again with the extra one."),

        "invalid_scope" => (
            ["A scope is misspelled or doesn't exist at this provider",
             "The client isn't allowed to ask for one of the scopes"],
            "Request fewer scopes to find the one refused, then allow it for this client at your provider."),

        "unauthorized_client" => (
            ["This grant or response type isn't enabled for the client"],
            "Enable this flow for the client at your provider, or use the flow it was registered for."),

        "unsupported_grant_type" or "unsupported_response_type" => (
            ["The provider doesn't offer this flow, or it is switched off"],
            "Check the discovery document's supported grant and response types, and the client's settings."),

        "invalid_request" => (
            ["A required parameter is missing, repeated or malformed",
             "The provider needs a parameter of its own, such as audience, or requires PKCE"],
            ReadReason),

        "access_denied" => (
            ["The user declined or cancelled",
             "A policy at the provider refused this user or this client"],
            "Your app should treat this as a normal outcome and offer to start again. If nobody declined, check the user's assignment and consent settings."),

        "login_required" or "consent_required" or "interaction_required" or "account_selection_required" => (
            ["The request said not to show a page (prompt=none), but the user has to sign in or consent"],
            "Send the request again without prompt=none."),

        "expired_token" => (
            ["The device code expired before the sign-in was approved"],
            "Start the flow again to get a new code."),

        "server_error" or "temporarily_unavailable" => (
            ["The provider failed or is overloaded"],
            "Try again later, and check the provider's logs or status page."),

        _ => (
            ["The provider uses this code for its own purpose, or for a case the standard doesn't name"],
            ReadReason),
    };

    private static List<string> InvalidGrantCauses(string? grantType) => grantType switch
    {
        "authorization_code" =>
            ["The code was already used or has expired",
             "The redirect_uri differs from the one sent to /authorize",
             "The code was issued to another client, or the code_verifier doesn't match"],
        "refresh_token" =>
            ["The refresh token expired, was revoked, or was already used",
             "It was issued to another client"],
        "password" => ["Wrong username or password", "The account is locked, or needs a second factor this flow can't provide"],
        _ => ["The grant is wrong, expired, revoked or already used"],
    };

    private static string InvalidGrantFix(string? grantType) => grantType switch
    {
        "authorization_code" => "Run the flow again for a new code, and send the same redirect_uri in both requests.",
        "refresh_token" => "Sign in again to get a new refresh token, and use the client ID that it was issued to.",
        "password" => "Check the test user's credentials.",
        _ => "Start the flow again.",
    };
}
