namespace AevumLux.TestIdentityServer;

/// <summary>
/// Describes the client(s) for one demo scenario. Loaded from a JSON file under Scenarios/ —
/// every scenario file is loaded and its clients registered together at startup, so all
/// scenarios are simultaneously available on one always-running server. Switching what you're
/// testing is done entirely from AevumLux's own scenario picker, not by restarting this server.
/// </summary>
public sealed class ScenarioOptions
{
    /// <summary>Short name shown in logs on startup, matching the scenario file name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>One-line description of what this scenario demonstrates.</summary>
    public string Description { get; set; } = string.Empty;

    public List<ScenarioClient> Clients { get; set; } = [];
}

/// <summary>A single OAuth client registered for this scenario.</summary>
public sealed class ScenarioClient
{
    /// <summary>The client_id a caller must present.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// The client_secret a caller must present. Deliberately mismatched in
    /// "wrong secret"-style scenarios by setting this to a different value
    /// than what the corresponding AevumLux seeded provider holds. Empty/null
    /// for public clients (authorization_code + PKCE without a client secret).
    /// </summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Display name shown in logs only.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Scopes this client is permitted to request via client_credentials.</summary>
    public List<string> AllowedScopes { get; set; } = [];

    /// <summary>
    /// Which grant types this client may use. "client_credentials", "authorization_code",
    /// "refresh_token", "device_code", "password" (ROPC) and
    /// "implicit" are supported. Defaults to
    /// client_credentials for backward compatibility with the existing cc- scenarios.
    /// </summary>
    public List<string> GrantTypes { get; set; } = ["client_credentials"];

    /// <summary>
    /// Redirect URIs this client is permitted to use for authorization_code flows.
    /// Required when GrantTypes includes "authorization_code".
    /// </summary>
    public List<string> RedirectUris { get; set; } = [];

    /// <summary>
    /// Web origins of single-page apps that may call this server from a browser: the discovery document,
    /// the keys, the token endpoint and UserInfo answer them with the CORS headers a browser needs. An origin
    /// listed by no client gets none, as at most providers. Leave empty for a client that is not a browser app.
    /// </summary>
    public List<string> CorsOrigins { get; set; } = [];

    /// <summary>
    /// When true, this client is public (no client_secret) and must use PKCE.
    /// Applies to authorization_code clients only.
    /// </summary>
    public bool IsPublicClient { get; set; }

    /// <summary>
    /// When true, an unregistered redirect_uri is answered with an HTML error page, as real
    /// providers do, instead of OpenIddict's few lines of plain text.
    /// </summary>
    public bool ShowErrorPage { get; set; }

    /// <summary>
    /// When set, this client's ID tokens also name this other application in aud, and in azp say
    /// they were issued to it. A correct client rejects them.
    /// </summary>
    public string? ExtraIdTokenAudience { get; set; }

    /// <summary>
    /// Fixed test username shown/required on the login page rendered by /connect/authorize
    /// and /connect/verify. Set for any scenario whose flow involves a browser login step
    /// (authorization_code, implicit, device_code) so the login feels like an actual step
    /// instead of an instant, invisible auto-sign-in.
    /// </summary>
    public string? TestUsername { get; set; }

    /// <summary>Fixed test password paired with <see cref="TestUsername"/>.</summary>
    public string? TestPassword { get; set; }

    /// <summary>The "sub" of the test user this client signs in. Required wherever a username is set.</summary>
    public string? TestUserId { get; set; }

    /// <summary>The user's name, put in the tokens when "profile" is asked for. Leave out for a user with no name.</summary>
    public string? TestName { get; set; }

    /// <summary>The user's email, put in the tokens when "email" is asked for. Leave out for a user with no email.</summary>
    public string? TestEmail { get; set; }

    /// <summary>
    /// Overrides the access token lifetime for tokens issued to this specific client, via
    /// OpenIddict's per-identity ClaimsIdentity.SetAccessTokenLifetime — independent of every
    /// other client on this same server. Null means "use the server default" (15 minutes).
    /// Only cc-expired-tokens sets this (to 1 second); everything else is null, which is what
    /// lets every scenario's clients coexist on one always-running server instead of each
    /// needing its own process with its own server-wide lifetime.
    /// </summary>
    public TimeSpan? AccessTokenLifetime { get; set; }

    /// <summary>
    /// Adds a Cancel button to the sign-in page. Pressing it ends the request the way a person saying
    /// no does: the browser is sent back to the app with error=access_denied and the state. (The
    /// device flow's approval screen always has Allow and Cancel, so it needs no setting.)
    /// </summary>
    public bool OfferDecline { get; set; }

    /// <summary>
    /// Put the access token's permissions in "scp" (a space-separated string) and add a "roles" list,
    /// the way Microsoft Entra does, instead of the standard "scope" claim.
    /// </summary>
    public bool ScopeAsScp { get; set; }

    /// <summary>The values of the "roles" claim, used with <see cref="ScopeAsScp"/>.</summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>
    /// When set, only these scopes are granted, whatever was asked for. The token response says which.
    /// </summary>
    public List<string>? GrantedScopes { get; set; }

    /// <summary>How long a code from /authorize stays valid. Zero means it has already expired when the app gets it.</summary>
    public TimeSpan? AuthorizationCodeLifetime { get; set; }

    /// <summary>How long a refresh token stays valid. Zero means it has already expired when the app gets it.</summary>
    public TimeSpan? RefreshTokenLifetime { get; set; }

    /// <summary>How long a device_code and its user_code stay valid.</summary>
    public TimeSpan? DeviceCodeLifetime { get; set; }
}
