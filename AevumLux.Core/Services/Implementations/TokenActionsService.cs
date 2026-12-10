using System.Text.Encodings.Web;
using System.Text.Json;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.Core.Services.Implementations;

/// <summary>UserInfo (OpenID Connect Core 5.3), introspection (RFC 7662) and revocation (RFC 7009).</summary>
public sealed class TokenActionsService : ITokenActionsService
{
    private readonly HttpClient _httpClient;

    public TokenActionsService(HttpClient httpClient)
    {
        _httpClient = Guard.AgainstNull(httpClient, nameof(httpClient));
    }

    /// <inheritdoc/>
    public async Task<FlowStep> RunAsync(
        TokenAction action,
        DiscoveryDocument discovery,
        OidcProvider provider,
        string token,
        string rawClientSecret,
        CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(discovery, nameof(discovery));
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNullOrWhiteSpace(token, nameof(token));

        var (title, endpoint, endpointName) = action switch
        {
            TokenAction.UserInfo => ("UserInfo", discovery.UserinfoEndpoint, "userinfo_endpoint"),
            TokenAction.Introspect => ("Introspection", discovery.IntrospectionEndpoint, "introspection_endpoint"),
            _ => ("Revocation", discovery.RevocationEndpoint, "revocation_endpoint"),
        };

        if (string.IsNullOrWhiteSpace(endpoint))
            throw new InvalidOperationException($"This provider's discovery document has no {endpointName}, so it doesn't offer {title.ToLowerInvariant()}.");

        var step = new FlowStep { StepNumber = 1, Title = title, StartedAt = DateTime.UtcNow };
        using var message = action == TokenAction.UserInfo
            ? BuildUserInfoRequest(step, endpoint, token)
            : BuildTokenRequest(step, endpoint, provider, token, rawClientSecret);
        step.InYourApp = Guidance(action);

        using var response = await _httpClient.SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        // A rejected bearer token is often described only in the WWW-Authenticate header.
        if (string.IsNullOrWhiteSpace(body) && response.Headers.WwwAuthenticate.Count > 0)
            body = "WWW-Authenticate: " + string.Join(", ", response.Headers.WwwAuthenticate);

        step.Response = new HttpResponseDetail
        {
            StatusCode = (int)response.StatusCode,
            ReasonPhrase = response.ReasonPhrase ?? string.Empty,
            Body = PrettyPrint(body),
        };
        step.Status = response.IsSuccessStatusCode ? FlowStepStatus.Success : FlowStepStatus.Failed;
        step.ResponseExplanation = Explain(action, response.IsSuccessStatusCode, body);
        step.CompletedAt = DateTime.UtcNow;
        return step;
    }

    private static HttpRequestMessage BuildUserInfoRequest(FlowStep step, string endpoint, string token)
    {
        step.Request = new HttpRequestDetail
        {
            Method = "GET",
            Url = endpoint,
            Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token },
        };

        var message = new HttpRequestMessage(HttpMethod.Get, endpoint);
        message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        return message;
    }

    private static HttpRequestMessage BuildTokenRequest(FlowStep step, string endpoint, OidcProvider provider, string token, string rawClientSecret)
    {
        var form = new Dictionary<string, string> { ["token"] = token };
        if (!string.IsNullOrWhiteSpace(provider.ClientId))
            form["client_id"] = provider.ClientId;
        if (!string.IsNullOrWhiteSpace(rawClientSecret))
            form["client_secret"] = rawClientSecret;
        var authorization = FlowSimulatorService.TakeBasicAuthorization(provider, form);

        var headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" };
        if (authorization is not null)
            headers["Authorization"] = authorization;

        step.Request = new HttpRequestDetail
        {
            Method = "POST",
            Url = endpoint,
            Headers = headers,
            Body = string.Join("&", form.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")),
        };

        var message = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) };
        if (authorization is not null)
            message.Headers.TryAddWithoutValidation("Authorization", authorization);
        return message;
    }

    private static string Explain(TokenAction action, bool succeeded, string body) => (action, succeeded) switch
    {
        (TokenAction.UserInfo, true) => "These are the claims the provider releases about this user for the scopes in the token. They can differ from what the tokens themselves carry.",
        (TokenAction.UserInfo, false) => "The provider refused. The access token must be unexpired, issued by this provider, and requested with the openid scope.",
        (TokenAction.Introspect, true) when IsActive(body) => "The token is active.",
        (TokenAction.Introspect, true) => "The token is not active: expired, revoked, unknown, or not one this client may ask about. This is a normal answer, not an error.",
        (TokenAction.Introspect, false) => "The provider refused the caller. Introspection usually needs a confidential client with its secret.",
        (TokenAction.Revoke, true) => "Accepted. A provider answers the same way for a token it doesn't know, so use Introspect to confirm. A self-contained JWT access token may still be accepted by APIs until it expires.",
        _ => "The provider refused. Check that this client is the one the token was issued to, and whether it needs a secret.",
    };

    private static string Guidance(TokenAction action) => action switch
    {
        TokenAction.UserInfo => "You need: userinfo_endpoint (from discovery) and an access token requested with openid.\nDo: GET it with 'Authorization: Bearer <access_token>'. Check that sub matches the sub in your ID token before using the claims.",
        TokenAction.Introspect => "You need: introspection_endpoint, the token, and your API's or client's own credentials.\nDo: POST token=... from a server, never from a browser. Treat anything but active=true as not valid. APIs use this for opaque tokens; JWTs are normally checked locally.",
        _ => "You need: revocation_endpoint, the token and your client_id (plus the secret for a confidential client).\nDo: POST token=... when the user signs out, starting with the refresh token. Then delete your own copy and end your session too.",
    };

    private static bool IsActive(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string PrettyPrint(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
