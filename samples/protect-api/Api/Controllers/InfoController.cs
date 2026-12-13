using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api")]
public class InfoController : ControllerBase
{
    // Open to everyone: the one thing that has to say so. Everything else needs a token, because
    // Program.cs makes that the rule (the fallback policy).
    [AllowAnonymous]
    [HttpGet("health")]
    public IActionResult Health() => Ok(new { status = "ok" });

    // Any valid token will do. Handy to see what your API actually received.
    [HttpGet("me")]
    public IActionResult Me() => Ok(new
    {
        sub = User.FindFirst("sub")?.Value,
        scopes = User.FindAll("scope").SelectMany(c => c.Value.Split(' ')),
        roles = User.FindAll("role").Select(c => c.Value),
    });
}
