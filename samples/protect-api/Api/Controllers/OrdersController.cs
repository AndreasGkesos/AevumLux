using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/orders")]
public class OrdersController(OrderStore store, IAuthorizationService authorization) : ControllerBase
{
    // The scope "orders.read" (a policy defined in Program.cs): may this caller read orders at all?
    // Then only their own are returned. The caller is always taken from the token, never from the request.
    [HttpGet]
    [Authorize("orders.read")]
    public IEnumerable<Order> List() => store.ForOwner(User.FindFirst("sub")!.Value);

    // The scope lets the caller in; the OrderOwner check says whether this order is theirs.
    // For someone else's order the answer is 404, the same as for one that doesn't exist, so a caller
    // can't find out which orders exist by trying numbers.
    [HttpGet("{id:int}")]
    [Authorize("orders.read")]
    public async Task<ActionResult<Order>> Get(int id)
    {
        var order = store.Find(id);
        if (order is null || !(await authorization.AuthorizeAsync(User, order, "OrderOwner")).Succeeded)
            return NotFound();

        return order;
    }

    // [ApiController] has already answered 400 if the body breaks the rules in NewOrder.
    [HttpPost]
    [Authorize("orders.write")]
    public ActionResult<Order> Create(NewOrder body)
    {
        var order = store.Add(User.FindFirst("sub")!.Value, body);
        return CreatedAtAction(nameof(Get), new { id = order.Id }, order);
    }

    // Two attributes mean both must pass: the scope AND the role. The scope says the token may write,
    // the role says this person is an administrator.
    [HttpDelete("{id:int}")]
    [Authorize("orders.write")]
    [Authorize(Roles = "admin")]
    public IActionResult Delete(int id) => store.Remove(id) ? NoContent() : NotFound();

    // A policy by name, defined in Program.cs. Better than Roles = "..." when the rule is more than one word
    // or used in many places: change it there once.
    [HttpGet("all")]
    [Authorize("admin")]
    public IEnumerable<Order> ListAll() => store.All();
}
