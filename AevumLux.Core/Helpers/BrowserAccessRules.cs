using AevumLux.Core.Models;

namespace AevumLux.Core.Helpers;

/// <summary>
/// The rules a browser applies to a cross-origin request made with fetch and no cookies (the Fetch
/// standard's CORS protocol), as far as a single-page app talking to an identity provider meets them.
/// </summary>
public static class BrowserAccessRules
{
    private const string AllowOrigin = "Access-Control-Allow-Origin";
    private const string AllowMethods = "Access-Control-Allow-Methods";
    private const string AllowHeaders = "Access-Control-Allow-Headers";

    // A browser asks first (the preflight) only for other methods or headers than these.
    private static readonly string[] SimpleMethods = ["GET", "HEAD", "POST"];

    /// <summary>
    /// The origin a browser puts in the Origin header for a page at this address: scheme, host and port,
    /// without the port when it is the scheme's usual one. Null for anything that is not a web page, such
    /// as the custom scheme of a mobile app.
    /// </summary>
    public static string? OriginOf(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;

    /// <summary>Checks the answer to the request itself.</summary>
    public static BrowserAccessCheck CheckAnswer(string name, string origin, HttpResponseMessage response)
    {
        var problem = OriginProblem(origin, response);
        return problem is null
            ? new BrowserAccessCheck { Name = name, Passed = true, Detail = $"{AllowOrigin}: {Value(response, AllowOrigin)}" }
            : new BrowserAccessCheck { Name = name, Detail = problem };
    }

    /// <summary>
    /// Checks the answer to the preflight: the OPTIONS request a browser sends before a request that uses
    /// another method or a header such as Authorization. When it fails the browser does not send the request at all.
    /// </summary>
    public static BrowserAccessCheck CheckPreflight(string name, string origin, string method, IReadOnlyList<string> headers, HttpResponseMessage response)
    {
        var problem = PreflightProblem(origin, method, headers, response);
        return problem is null
            ? new BrowserAccessCheck { Name = name, Passed = true, Detail = $"Answered {(int)response.StatusCode}, and allows {method}{(headers.Count > 0 ? " with " + string.Join(", ", headers) : "")} from {origin}." }
            : new BrowserAccessCheck { Name = name, Detail = problem + " A browser stops here and never sends the request." };
    }

    private static string? PreflightProblem(string origin, string method, IReadOnlyList<string> headers, HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            return $"The preflight was answered {(int)response.StatusCode}; a browser needs a 2xx. A server that refuses OPTIONS, or checks the sign-in before it answers CORS, fails here.";

        if (OriginProblem(origin, response) is { } originProblem)
            return originProblem;

        if (!SimpleMethods.Contains(method, StringComparer.OrdinalIgnoreCase)
            && !Lists(response, AllowMethods, method))
            return $"{AllowMethods} does not list {method}.";

        foreach (var header in headers)
        {
            // A * covers every header except Authorization, which has to be named.
            var named = Lists(response, AllowHeaders, header, wildcardCounts: !header.Equals("authorization", StringComparison.OrdinalIgnoreCase));
            if (!named)
                return header.Equals("authorization", StringComparison.OrdinalIgnoreCase)
                    ? $"{AllowHeaders} does not name authorization. A * does not cover it: it has to be listed."
                    : $"{AllowHeaders} does not list {header}.";
        }

        return null;
    }

    private static string? OriginProblem(string origin, HttpResponseMessage response)
    {
        var values = Values(response, AllowOrigin);
        if (values.Count == 0)
            return $"The answer has no {AllowOrigin} header.";

        // Several values, or a list in one, are refused by browsers.
        if (values.Count > 1 || values[0].Contains(','))
            return $"{AllowOrigin} has more than one value ({string.Join(", ", values)}); a browser accepts exactly one.";

        var allowed = values[0].Trim();
        return allowed == "*" || allowed == origin
            ? null
            : $"{AllowOrigin} is {allowed}, not {origin}. The origin must match exactly: scheme, host and port.";
    }

    private static List<string> Values(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? [.. values] : [];

    private static string Value(HttpResponseMessage response, string name) => string.Join(", ", Values(response, name));

    private static bool Lists(HttpResponseMessage response, string name, string wanted, bool wildcardCounts = true) =>
        Values(response, name)
            .SelectMany(v => v.Split(','))
            .Select(v => v.Trim())
            .Any(v => v.Equals(wanted, StringComparison.OrdinalIgnoreCase) || (wildcardCounts && v == "*"));
}
