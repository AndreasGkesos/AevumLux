using System.Text.Json.Serialization;

namespace AevumLux.Core.Models;

/// <summary>Represents a single step in an OIDC flow simulation timeline.</summary>
public sealed class FlowStep
{
    /// <summary>Gets or sets the step number (1-based) within the flow.</summary>
    public int StepNumber { get; set; }

    /// <summary>Gets or sets the short title for this step.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the plain English explanation of what this step does and why.</summary>
    public string Explanation { get; set; } = string.Empty;

    /// <summary>
    /// What the developer's own app has to do at this step, as opposed to <see cref="Explanation"/>,
    /// which describes what the simulator does.
    /// </summary>
    public string? InYourApp { get; set; }

    /// <summary><see cref="InYourApp"/> when it belongs on the client card.</summary>
    public string? ClientGuidance => HasClientCard ? InYourApp : null;

    /// <summary><see cref="InYourApp"/> for a step that only has a response card.</summary>
    public string? ResponseGuidance => HasClientCard ? null : InYourApp;

    /// <summary>Gets or sets the current execution status of this step.</summary>
    public FlowStepStatus Status { get; set; } = FlowStepStatus.Pending;

    /// <summary>Gets or sets the HTTP request details for this step, if applicable.</summary>
    public HttpRequestDetail? Request { get; set; }

    /// <summary>Gets or sets the HTTP response details for this step, if applicable.</summary>
    public HttpResponseDetail? Response { get; set; }

    /// <summary>What a browser would allow a single-page app to read, when the run asked for that check.</summary>
    public BrowserAccessResult? BrowserAccess { get; set; }

    /// <summary>Gets or sets the plain English explanation of the response or error.</summary>
    public string? ResponseExplanation { get; set; }

    /// <summary>Gets or sets the error detail if this step failed.</summary>
    public FlowError? Error { get; set; }

    /// <summary>The error of a step with no response card to show it on.</summary>
    public FlowError? ClientError => Response is null ? Error : null;

    /// <summary>
    /// When set, this step demonstrates a real but discouraged/deprecated pattern (Implicit,
    /// ROPC). Explains where the anti-pattern manifests in this exact step, what the concrete
    /// risk is, and why modern IdPs/OAuth 2.1 replaced it — shown in the UI alongside the
    /// step's real request/response so the deprecation isn't just asserted, it's visible.
    /// </summary>
    public string? DeprecationWarning { get; set; }

    /// <summary>Gets or sets the UTC time this step started executing.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>Gets or sets the UTC time this step completed.</summary>
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Whether the client side of the timeline has anything to show: a request it sent, or an
    /// action it took on its own (no request and no response), which would otherwise be invisible.
    /// </summary>
    public bool HasClientCard => Request is not null || Response is null;

    /// <summary>The outcome of a step that happens inside the client, with nothing sent or received.</summary>
    public string? LocalNote
    {
        get
        {
            if (Request is not null || Response is not null || Status is FlowStepStatus.InProgress or FlowStepStatus.Pending)
                return null;

            return Status switch
            {
                FlowStepStatus.Failed => null, // ClientError shows it.
                FlowStepStatus.Skipped => $"Not seen. {ResponseExplanation}".TrimEnd(),
                _ => $"Done inside AevumLux, nothing sent over the network. {ResponseExplanation}".TrimEnd(),
            };
        }
    }

    /// <summary>
    /// The equivalent curl command for this step's request, for copy-pasting outside the app.
    /// Contains any real secret/credential that was part of the request — never share as-is.
    /// </summary>
    public string? CurlCommand => Request is null ? null : BuildCurlCommand(Request);

    /// <summary>
    /// One line, double quotes and curl.exe, so it runs in PowerShell, cmd and Git Bash alike. (In
    /// PowerShell plain "curl" is another command.) Characters a shell would act on inside the
    /// quotes are percent-encoded, which means the same in a URL or a form body.
    /// </summary>
    private static string BuildCurlCommand(HttpRequestDetail request)
    {
        static string Safe(string value) => value.Replace("\"", "%22").Replace("$", "%24").Replace("`", "%60");

        var parts = new List<string> { "curl.exe", "-X", request.Method, $"\"{Safe(request.Url)}\"" };

        foreach (var header in request.Headers)
            parts.Add($"-H \"{header.Key}: {header.Value}\"");

        if (!string.IsNullOrEmpty(request.Body) && request.Method == "POST")
            parts.Add($"-d \"{Safe(request.Body)}\"");

        return string.Join(" ", parts);
    }
}

/// <summary>Represents the execution status of a flow step.</summary>
public enum FlowStepStatus
{
    Pending,
    InProgress,
    Success,
    Failed,
    Skipped
}

/// <summary>Captures the details of an outgoing HTTP request for display.</summary>
public sealed class HttpRequestDetail
{
    public string Method { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public Dictionary<string, string> Headers { get; set; } = [];
    public string? Body { get; set; }

    /// <summary>
    /// Per-parameter breakdown of this request's query-string/body fields — name, actual value,
    /// and a short explanation of what it is and who set it. Only populated for display when
    /// Flow Simulator's "Show flow explanations" setting is on; empty otherwise.
    /// </summary>
    public List<ParameterExplanation> Parameters { get; set; } = [];
}

/// <summary>Captures the details of an HTTP response for display.</summary>
public sealed class HttpResponseDetail
{
    public int StatusCode { get; set; }
    public string ReasonPhrase { get; set; } = string.Empty;
    public Dictionary<string, string> Headers { get; set; } = [];
    public string? Body { get; set; }

    /// <summary>
    /// Per-field breakdown of this response's body — name, actual value, and a short
    /// explanation of what it means. Only populated for display when Flow Simulator's
    /// "Show flow explanations" setting is on; empty otherwise.
    /// </summary>
    public List<ParameterExplanation> Parameters { get; set; } = [];
}

/// <summary>One request or response parameter, explained for the "Show flow explanations" breakdown table.</summary>
public sealed class ParameterExplanation
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Explanation { get; set; } = string.Empty;
}

/// <summary>Describes a flow step failure with context-aware explanation.</summary>
public sealed class FlowError
{
    public string ErrorCode { get; set; } = string.Empty;
    public string RawResponse { get; set; } = string.Empty;
    public string PlainEnglishExplanation { get; set; } = string.Empty;
    public List<string> LikelyCauses { get; set; } = [];
    public string ActionableFix { get; set; } = string.Empty;

    /// <summary><see cref="LikelyCauses"/> as a list to display, or null when there are none.</summary>
    [JsonIgnore]
    public string? LikelyCausesText => LikelyCauses.Count == 0 ? null : string.Join("\n", LikelyCauses.Select(c => "• " + c));
}
