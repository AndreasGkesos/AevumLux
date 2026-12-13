using Microsoft.AspNetCore.Authorization;

/// <summary>2. What may they do? The rules, each with a name that the controllers use in [Authorize].</summary>
public static class PolicySetup
{
    public static void AddOrderPolicies(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IAuthorizationHandler, ScopeHandler>();
        builder.Services.AddSingleton<IAuthorizationHandler, OrderOwnerHandler>();

        builder.Services.AddAuthorizationBuilder()
            // The rule for every endpoint that doesn't say otherwise: a valid token is needed. Forgetting an
            // attribute then leaves an endpoint closed, not open. Use [AllowAnonymous] for the rare public one.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            // One policy per scope. A controller says [Authorize("orders.read")] and has no idea how that is checked.
            .AddPolicy("orders.read", policy => policy.RequireAuthenticatedUser().AddRequirements(new ScopeRequirement("orders.read")))
            .AddPolicy("orders.write", policy => policy.RequireAuthenticatedUser().AddRequirements(new ScopeRequirement("orders.write")))
            // A role, read from the claim named by RoleClaimType above.
            .AddPolicy("admin", policy => policy.RequireRole("admin"))
            // Checked in code, with the order in hand: see OrdersController.Get.
            .AddPolicy("OrderOwner", policy => policy.AddRequirements(new OrderOwnerRequirement()));
    }
}
