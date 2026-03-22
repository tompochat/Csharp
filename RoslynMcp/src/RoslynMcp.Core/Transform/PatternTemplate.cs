using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Transform;

/// <summary>
/// Holds a parsed from/to pattern pair for the transform engine.
/// <para>
/// Placeholders like <c>{name}</c> are encoded as <c>__RMcp_name__</c> before parsing,
/// which produces valid C# identifiers that Roslyn can parse in any expression position.
/// </para>
/// </summary>
public sealed class PatternTemplate
{
    internal const string Prefix = "__RMcp_";
    internal const string Suffix = "__";
    private static readonly Regex PlaceholderRegex = new(@"\{(\w+)\}", RegexOptions.Compiled);

    public SyntaxNode FromNode { get; }
    public SyntaxNode ToNode { get; }
    /// <summary>True when the pattern was parsed as a statement; false for an expression.</summary>
    public bool IsStatement { get; }

    private PatternTemplate(SyntaxNode from, SyntaxNode to, bool isStatement)
    {
        FromNode = from;
        ToNode = to;
        IsStatement = isStatement;
    }

    /// <summary>
    /// Parses <paramref name="from"/> and <paramref name="to"/> as matching C# expression or
    /// statement patterns. Throws <see cref="ArgumentException"/> when parsing fails.
    /// </summary>
    public static PatternTemplate Parse(string from, string to)
    {
        var encodedFrom = Encode(from);
        var encodedTo = Encode(to);

        // Try expression first — covers the common method-call replacement use case
        var fromExpr = SyntaxFactory.ParseExpression(encodedFrom);
        if (!fromExpr.ContainsDiagnostics)
        {
            var toExpr = SyntaxFactory.ParseExpression(encodedTo);
            if (toExpr.ContainsDiagnostics)
                throw new ArgumentException(
                    $"The 'to' pattern '{to}' could not be parsed as a C# expression.");
            return new PatternTemplate(fromExpr, toExpr, isStatement: false);
        }

        // Fall back to statement (e.g. "return {x};" or "throw {ex};")
        var fromStmt = SyntaxFactory.ParseStatement(encodedFrom);
        if (!fromStmt.ContainsDiagnostics)
        {
            var toStmt = SyntaxFactory.ParseStatement(encodedTo);
            if (toStmt.ContainsDiagnostics)
                throw new ArgumentException(
                    $"The 'to' pattern '{to}' could not be parsed as a C# statement.");
            return new PatternTemplate(fromStmt, toStmt, isStatement: true);
        }

        throw new ArgumentException(
            $"The 'from' pattern '{from}' could not be parsed as a C# expression or statement. " +
            "Ensure the pattern is valid C# syntax with {placeholder} wildcards in expression positions.");
    }

    /// <summary>Encodes all <c>{name}</c> placeholders to valid C# identifier names.</summary>
    public static string Encode(string pattern) =>
        PlaceholderRegex.Replace(pattern, m => $"{Prefix}{m.Groups[1].Value}{Suffix}");

    /// <summary>Returns true and sets <paramref name="name"/> when <paramref name="node"/> is a placeholder.</summary>
    internal static bool IsPlaceholder(SyntaxNode node, out string name)
    {
        if (node is IdentifierNameSyntax id)
        {
            var text = id.Identifier.ValueText;
            if (text.StartsWith(Prefix, StringComparison.Ordinal) &&
                text.EndsWith(Suffix, StringComparison.Ordinal))
            {
                name = text[Prefix.Length..^Suffix.Length];
                return true;
            }
        }
        name = "";
        return false;
    }
}
