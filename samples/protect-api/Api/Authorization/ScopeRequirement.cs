using Microsoft.AspNetCore.Authorization;

/// <summary>"The caller's token must carry this scope."</summary>
public sealed class ScopeRequirement(string scope) : IAuthorizationRequirement
{
    public string Scope { get; } = scope;
}

public sealed class ScopeHandler : AuthorizationHandler<ScopeRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement)
    {
        // Most providers send "scope" as one space-separated string. Microsoft Entra calls the claim "scp".
        // Read the one your provider uses, or both, as here.
        var granted = context.User.FindAll("scope").Concat(context.User.FindAll("scp"))
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        if (granted.Contains(requirement.Scope))
            context.Succeed(requirement);

        // Not calling Fail: another handler for the same requirement may still succeed.
        return Task.CompletedTask;
    }
}
