using System.Diagnostics;

/// <summary>
/// Writes one line per request saying who called, what they asked for and how it ended. It sits after
/// UseAuthentication so it knows the caller, and wraps everything after it, so it also sees the 401 and
/// 403 answers that the authorization step produces. It never logs the token: anyone who can read the
/// log could then use it.
/// </summary>
public sealed class CallerLogMiddleware(RequestDelegate next, ILogger<CallerLogMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        await next(context);

        var caller = context.User.Identity?.IsAuthenticated == true ? context.User.FindFirst("sub")?.Value : "anonymous";
        logger.LogInformation("{Caller} {Method} {Path} -> {Status} in {Ms:0} ms",
            caller, context.Request.Method, context.Request.Path, context.Response.StatusCode,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}
