using System.Globalization;
using System.Text.Json;

namespace AevumLux.Core.Helpers;

/// <summary>
/// Reads numbers the way providers actually send them: as 5 or "5", and timestamps as whole or
/// fractional seconds, or (wrongly) as milliseconds.
/// </summary>
public static class LooseNumbers
{
    // Seconds past this are year 9999; a real timestamp this large can only be milliseconds.
    private const double LargestSeconds = 253_402_300_799;

    /// <summary>A JSON number, or a string holding one, as a double.</summary>
    public static bool TryRead(JsonElement element, out double value)
    {
        value = 0;
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false,
        } && double.IsFinite(value);
    }

    /// <summary>A whole number of seconds: 5, "5" and 5.0 all read as 5. False for zero or negative.</summary>
    public static bool TryReadSeconds(JsonElement element, out int seconds)
    {
        seconds = 0;
        if (!TryRead(element, out var value) || value <= 0 || value > int.MaxValue)
            return false;
        seconds = (int)Math.Ceiling(value);
        return true;
    }

    /// <summary>A Unix timestamp. <paramref name="inMilliseconds"/> is set when the value was too large to be seconds.</summary>
    public static DateTime? TryReadTimestamp(string text, out bool inMilliseconds)
    {
        inMilliseconds = false;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value < 0)
            return null;

        if (value > LargestSeconds)
        {
            value /= 1000;
            inMilliseconds = true;
        }

        return value > LargestSeconds ? null : DateTime.UnixEpoch.AddSeconds(value);
    }
}
