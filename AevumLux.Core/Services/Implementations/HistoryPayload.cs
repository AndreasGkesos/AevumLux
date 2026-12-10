using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Builds the JSON kept in Session History: what the user typed, and what came back.
/// Nothing is masked — history exists for debugging, lives in memory only, and so deliberately
/// includes tokens and secrets. Anything that ever persists or exports it must revisit that.
/// </summary>
public static class HistoryPayload
{
    /// <summary>
    /// For on-screen display only: leaves ampersands, quotes and non-ASCII readable instead of
    /// escaping them as unicode sequences. Not safe for embedding in HTML.
    /// </summary>
    public static readonly JsonSerializerOptions DisplayOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Serialises one action. <paramref name="result"/> is null when it failed outright.</summary>
    public static string Create(object input, object? result, string? error) =>
        JsonSerializer.Serialize(new { input, result, error }, DisplayOptions);

    /// <summary>Nests a JSON body as an object, rather than one long escaped string.</summary>
    public static object? AsJsonIfPossible(string? body)
    {
        if (body is null) return null;

        try
        {
            return JsonNode.Parse(body) ?? (object)body;
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
