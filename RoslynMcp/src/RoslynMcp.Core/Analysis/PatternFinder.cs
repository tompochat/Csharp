using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.FileSystemGlobbing;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class PatternFinder(WorkspaceManager workspaceManager)
{
    /// <summary>
    /// Finds all invocations of a method by name across one or more files.
    /// The <paramref name="fileOrGlob"/> parameter accepts either an exact path
    /// or a glob pattern like <c>src/**/*.cs</c>.
    /// </summary>
    public async Task<FindResult> FindByMethodCallAsync(
        string fileOrGlob,
        string methodName,
        int maxResults = 20,
        int offset = 0,
        CancellationToken ct = default)
    {
        var files = ExpandFiles(fileOrGlob);
        var allMatches = new List<FindMatch>();

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var tree = await workspaceManager.GetSyntaxTreeAsync(file, ct);
            var root = await tree.GetRootAsync(ct);
            var text = await tree.GetTextAsync(ct);

            var matches = root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(inv => MatchesMethodName(inv, methodName))
                .Select(inv => ToFindMatch(inv, file, text));

            allMatches.AddRange(matches);
        }

        return Paginate(allMatches, maxResults, offset);
    }

    /// <summary>
    /// Finds all syntax nodes of the given <see cref="SyntaxKind"/> name across one or more files.
    /// Example: <c>syntaxKind = "LocalDeclarationStatement"</c>.
    /// </summary>
    public async Task<FindResult> FindBySyntaxKindAsync(
        string fileOrGlob,
        string syntaxKind,
        int maxResults = 20,
        int offset = 0,
        CancellationToken ct = default)
    {
        if (!Enum.TryParse<SyntaxKind>(syntaxKind, ignoreCase: true, out var kind))
            throw new ArgumentException(
                $"Unknown SyntaxKind: '{syntaxKind}'. " +
                $"See https://learn.microsoft.com/dotnet/api/microsoft.codeanalysis.csharp.syntaxkind");

        var files = ExpandFiles(fileOrGlob);
        var allMatches = new List<FindMatch>();

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var tree = await workspaceManager.GetSyntaxTreeAsync(file, ct);
            var root = await tree.GetRootAsync(ct);
            var text = await tree.GetTextAsync(ct);

            var matches = root.DescendantNodesAndSelf()
                .Where(n => n.IsKind(kind))
                .Select(n => ToFindMatch(n, file, text));

            allMatches.AddRange(matches);
        }

        return Paginate(allMatches, maxResults, offset);
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static bool MatchesMethodName(InvocationExpressionSyntax inv, string methodName)
    {
        return inv.Expression switch
        {
            // obj.Method(args) — member access
            MemberAccessExpressionSyntax memberAccess =>
                memberAccess.Name.Identifier.Text.Equals(methodName, StringComparison.Ordinal),

            // Method(args) — simple invocation
            IdentifierNameSyntax identifier =>
                identifier.Identifier.Text.Equals(methodName, StringComparison.Ordinal),

            // this.Method(args) or base.Method(args)
            MemberBindingExpressionSyntax binding =>
                binding.Name.Identifier.Text.Equals(methodName, StringComparison.Ordinal),

            _ => false,
        };
    }

    private static FindMatch ToFindMatch(SyntaxNode node, string filePath, Microsoft.CodeAnalysis.Text.SourceText text)
    {
        var lineSpan = node.GetLocation().GetLineSpan();
        var lineNumber = lineSpan.StartLinePosition.Line + 1;
        var lineText = text.Lines[lineSpan.StartLinePosition.Line].ToString();

        return new FindMatch(
            File: filePath,
            Line: lineNumber,
            Code: TokenOptimizer.StripIndentation(lineText));
    }

    private static FindResult Paginate(List<FindMatch> all, int maxResults, int offset)
    {
        var total = all.Count;
        var page = all.Skip(offset).Take(maxResults).ToList();
        return new FindResult(
            TotalMatches: total,
            Returned: page.Count,
            Offset: offset,
            HasMore: offset + page.Count < total,
            Matches: page);
    }

    /// <summary>
    /// Expands a file path, glob pattern, or semicolon-separated list of either
    /// to a deduplicated list of absolute .cs file paths.
    /// </summary>
    public static IReadOnlyList<string> ExpandFiles(string fileOrGlob)
    {
        // Semicolon-separated list — expand each segment and merge
        if (fileOrGlob.Contains(';'))
        {
            return fileOrGlob
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .SelectMany(ExpandSingle)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return ExpandSingle(fileOrGlob);
    }

    private static IReadOnlyList<string> ExpandSingle(string fileOrGlob)
    {
        // If it contains no glob chars, treat as a direct path
        if (!fileOrGlob.Contains('*') && !fileOrGlob.Contains('?'))
        {
            var full = Path.GetFullPath(fileOrGlob);
            if (!File.Exists(full))
                throw new FileNotFoundException($"File not found: {full}", full);
            if (!full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Expected a .cs file: {full}");
            return [full];
        }

        // Glob pattern — resolve relative to cwd
        // Split the pattern into a base directory (the longest non-glob prefix) and the glob part.
        var (baseDir, pattern) = SplitGlobPattern(fileOrGlob);

        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        matcher.AddInclude(pattern);

        return matcher
            .GetResultsInFullPath(baseDir)
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList();
    }

    private static (string BaseDir, string Pattern) SplitGlobPattern(string fileOrGlob)
    {
        // Normalize path separators
        var normalized = fileOrGlob.Replace('\\', '/');
        var parts = normalized.Split('/');

        // Find the first segment that contains a glob character
        var nonGlobParts = parts.TakeWhile(p => !p.Contains('*') && !p.Contains('?')).ToList();
        var globParts = parts.Skip(nonGlobParts.Count).ToList();

        string baseDir;
        string pattern;

        if (nonGlobParts.Count == 0)
        {
            baseDir = Directory.GetCurrentDirectory();
            pattern = normalized;
        }
        else
        {
            var candidateBase = Path.GetFullPath(string.Join(Path.DirectorySeparatorChar, nonGlobParts));
            baseDir = Directory.Exists(candidateBase) ? candidateBase : Directory.GetCurrentDirectory();
            pattern = string.Join('/', globParts);
        }

        return (baseDir, pattern);
    }
}
