namespace RoslynMcp.Core.Output;

/// <summary>
/// Strips leading indentation from code snippets returned in tool responses
/// to reduce token usage without affecting readability.
/// </summary>
public static class TokenOptimizer
{
    public static string StripIndentation(string code)
    {
        if (string.IsNullOrEmpty(code))
            return code;

        var lines = code.Split('\n');
        return string.Join('\n', lines.Select(TrimLeading));
    }

    private static string TrimLeading(string line)
    {
        var i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
            i++;
        return i == 0 ? line : line[i..];
    }

    /// <summary>Truncates text to at most <paramref name="maxChars"/> chars, appending "…" if trimmed.</summary>
    public static string Truncate(string text, int maxChars = 120)
    {
        if (text.Length <= maxChars) return text;
        return text[..maxChars] + "…";
    }
}
