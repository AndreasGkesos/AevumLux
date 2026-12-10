using AevumLux.Core.Models;

namespace AevumLux.Core.Services.Interfaces;

/// <summary>A question or instruction about a token that only the identity provider can answer.</summary>
public enum TokenAction
{
    UserInfo,
    Introspect,
    Revoke
}

/// <summary>Calls the UserInfo, introspection and revocation endpoints.</summary>
public interface ITokenActionsService
{
    /// <summary>
    /// Runs <paramref name="action"/> against the endpoint named in <paramref name="discovery"/> and
    /// returns the request and response as a step. Throws if the provider doesn't list the endpoint.
    /// </summary>
    Task<FlowStep> RunAsync(
        TokenAction action,
        DiscoveryDocument discovery,
        OidcProvider provider,
        string token,
        string rawClientSecret,
        CancellationToken cancellationToken = default);
}
