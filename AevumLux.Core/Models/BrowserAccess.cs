using System.Text.Json.Serialization;

namespace AevumLux.Core.Models;

/// <summary>
/// What a browser would let a single-page app do with the provider's answers. AevumLux is not a
/// browser and cannot enforce CORS; it sends the requests a browser would, with the Origin a browser
/// would add, and reports whether the answers carry what the browser looks for.
/// </summary>
public sealed class BrowserAccessResult
{
    /// <summary>The web origin of the app: scheme, host and port of its redirect URI.</summary>
    public string Origin { get; set; } = string.Empty;

    /// <summary>Why nothing was checked, such as a redirect URI that is not a web address. Null when the checks ran.</summary>
    public string? NotChecked { get; set; }

    public List<BrowserAccessCheck> Checks { get; set; } = [];

    [JsonIgnore]
    public bool Allowed => NotChecked is null && Checks.All(c => c.Passed);

    /// <summary>The summary at the top of the panel, which says once what a browser does when an answer is blocked.</summary>
    [JsonIgnore]
    public string Headline =>
        NotChecked ?? (Allowed
            ? $"A browser would let a page at {Origin} read these answers."
            : $"A browser would block a page at {Origin} from reading at least one of these answers. A request that is sent is still handled by the server, but the browser hides the answer from your JavaScript, which sees only a network error.");
}

/// <summary>The outcome of one request, or of the preflight that comes before it.</summary>
public sealed class BrowserAccessCheck
{
    /// <summary>What was asked, such as "Token endpoint".</summary>
    public string Name { get; set; } = string.Empty;

    public bool Passed { get; set; }

    /// <summary>What was found and, when it failed, what the browser would do.</summary>
    public string Detail { get; set; } = string.Empty;

    [JsonIgnore]
    public string Mark => Passed ? "✓" : "✗";
}
