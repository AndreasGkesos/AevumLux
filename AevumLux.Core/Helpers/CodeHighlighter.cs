using System.Text.RegularExpressions;

namespace AevumLux.Core.Helpers;

public enum CodeTokenKind { Plain, Comment, Text, Keyword, Number }

/// <summary>
/// Splits a code sample into parts to colour. Deliberately small: it covers the C#, TypeScript and
/// HTML shown in the guides, not those languages in full.
/// </summary>
public static class CodeHighlighter
{
    private const string Keywords =
        "abstract|as|async|await|base|bool|break|case|catch|class|const|continue|default|do|else|enum|" +
        "export|extends|false|finally|for|foreach|from|function|get|if|import|in|int|interface|is|let|" +
        "namespace|new|not|null|object|of|out|override|private|public|readonly|record|return|sealed|set|" +
        "static|string|switch|this|throw|true|try|type|typeof|undefined|using|var|void|while|with|yield";

    // One scan from left to right: whatever starts first wins, so "http://" inside a string stays a string.
    private static readonly Regex Code = new(
        """
        (?<comment>//[^\n]*|/\*[\s\S]*?\*/)
        |(?<text>\$*"{3}[\s\S]*?"{3}|[$@]*"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)
        |(?<number>\b\d[\d_.]*\b)
        |(?<keyword>(?<![.\w])(?:
        """ + Keywords + """
        )\b)
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.Compiled);

    private static readonly Regex Html = new(
        """(?<comment><!--[\s\S]*?-->)|(?<text>"[^"\n]*")|(?<keyword></?[A-Za-z!][\w-]*|/?>)""",
        RegexOptions.Compiled);

    /// <summary>The sample in order, as parts of one kind each. Joined, they are the input again.</summary>
    /// <param name="code">The sample.</param>
    /// <param name="fileName">Decides the language. Anything that isn't a code file stays plain.</param>
    public static IReadOnlyList<(string Value, CodeTokenKind Kind)> Split(string code, string fileName)
    {
        var name = fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        var pattern = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".cs" or ".ts" => Code,
            ".html" => Html,
            _ => null,
        };

        if (pattern is null)
            return [(code, CodeTokenKind.Plain)];

        var parts = new List<(string, CodeTokenKind)>();
        var end = 0;
        foreach (Match match in pattern.Matches(code))
        {
            if (match.Index > end)
                parts.Add((code[end..match.Index], CodeTokenKind.Plain));

            var kind = match.Groups["comment"].Success ? CodeTokenKind.Comment
                : match.Groups["text"].Success ? CodeTokenKind.Text
                : match.Groups["number"].Success ? CodeTokenKind.Number
                : CodeTokenKind.Keyword;
            parts.Add((match.Value, kind));
            end = match.Index + match.Length;
        }

        if (end < code.Length)
            parts.Add((code[end..], CodeTokenKind.Plain));

        return parts;
    }
}
