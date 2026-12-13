using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

/// <summary>
/// "The caller may use this particular order": it is theirs, or they are an administrator. A scope says
/// what kind of thing a caller may do. Only a check like this one says which things, and leaving it
/// out is the most common hole in real APIs: anyone with a valid token could read anyone's orders.
/// </summary>
public sealed class OrderOwnerRequirement : IAuthorizationRequirement;

public sealed class OrderOwnerHandler : AuthorizationHandler<OrderOwnerRequirement, Order>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OrderOwnerRequirement requirement, Order order)
    {
        if (context.User.FindFirstValue("sub") == order.OwnerId || context.User.IsInRole("admin"))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
