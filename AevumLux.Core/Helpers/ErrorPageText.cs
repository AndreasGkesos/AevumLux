using System.Net;
using System.Text.RegularExpressions;

namespace AevumLux.Core.Helpers;

/// <summary>Turns a provider's error response into text worth reading in a step card.</summary>
public static class ErrorPageText
{
    private const int MaxLength = 2000;

    /// <summary>Plain text and JSON are kept as they are; a web page is reduced to its visible words.</summary>
    public static string From(string? body)
    {
        var text = body?.Trim() ?? string.Empty;

        if (text.StartsWith('<'))
        {
            text = Regex.Replace(text, @"<(script|style|svg)\b[^>]*(?<!/)>.*?</\1>|<!--.*?-->", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"</(p|div|h\d|li|tr|title)>|<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", " "));
            text = string.Join('\n', text.Split('\n')
                .Select(line => Regex.Replace(line, @"\s+", " ").Trim())
                .Where(line => line.Length > 0));
        }

        return text.Length <= MaxLength ? text : text[..MaxLength] + "…";
    }
}
