namespace AevumLux.Core.Helpers;

/// <summary>
/// Provider-specific request parameters typed by the developer, such as audience or
/// access_type, one name=value per line.
/// </summary>
public static class ExtraParameters
{
    // The simulator sets these itself; replacing one would break the flow or what its step claims.
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "response_type", "response_mode", "client_id", "client_secret", "redirect_uri", "scope", "state", "nonce",
        "code_challenge", "code_challenge_method", "code_verifier", "grant_type", "code", "device_code",
        "refresh_token", "username", "password",
    };

    /// <summary>Reads the lines, or throws <see cref="FormatException"/> saying which one is unusable.</summary>
    public static IReadOnlyList<(string Name, string Value)> Parse(string? text)
    {
        var parameters = new List<(string Name, string Value)>();

        // A WinUI TextBox ends its lines with a bare carriage return.
        foreach (var line in (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');
            var name = separator < 0 ? string.Empty : line[..separator].Trim();
            if (name.Length == 0)
                throw new FormatException($"Write each extra parameter as name=value. This line isn't: {line}");
            if (Reserved.Contains(name))
                throw new FormatException($"'{name}' can't be an extra parameter: the simulator sets it from the fields above or generates it.");
            if (parameters.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException($"'{name}' is listed twice in the extra parameters.");

            parameters.Add((name, line[(separator + 1)..].Trim()));
        }

        return parameters;
    }
}
