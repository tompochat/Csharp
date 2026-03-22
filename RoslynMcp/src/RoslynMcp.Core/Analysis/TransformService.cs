using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Transform;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class TransformService(WorkspaceManager workspaceManager)
{
    /// <summary>
    /// Finds (and optionally applies) all occurrences of <paramref name="from"/> pattern
    /// replaced by <paramref name="to"/> pattern across one or more C# files.
    /// </summary>
    public async Task<TransformResult> TransformAsync(
        string fileOrGlob,
        string from,
        string to,
        bool dryRun = false,
        int maxResults = 20,
        int offset = 0,
        CancellationToken ct = default)
    {
        PatternTemplate template;
        try
        {
            template = PatternTemplate.Parse(from, to);
        }
        catch (ArgumentException ex)
        {
            return TransformResult.FromError(ex.Message);
        }

        IReadOnlyList<string> files;
        try
        {
            files = PatternFinder.ExpandFiles(fileOrGlob);
        }
        catch (Exception ex)
        {
            return TransformResult.FromError(ex.Message);
        }

        var gitWarning = await CheckGitAsync(files, ct);

        // Collect all matches (needed both for reporting and for deciding which files to write)
        var allMatches = new List<TransformMatch>();
        foreach (var filePath in files)
        {
            ct.ThrowIfCancellationRequested();
            allMatches.AddRange(await FindMatchesAsync(filePath, template, ct));
        }

        var total = allMatches.Count;
        var page = allMatches.Skip(offset).Take(maxResults).ToList();
        var filesAffected = allMatches.Select(m => m.File).Distinct().Count();

        if (dryRun || total == 0)
        {
            return new TransformResult(
                DryRun: dryRun,
                TotalMatches: total,
                FilesAffected: filesAffected,
                Returned: page.Count,
                Offset: offset,
                HasMore: offset + page.Count < total,
                Matches: page,
                GitWarning: gitWarning,
                ValidationError: null,
                Error: null);
        }

        // Apply: only process files that had matches
        var affectedFilePaths = allMatches.Select(m => m.File).Distinct().ToList();
        var validationErrors = new List<string>();
        foreach (var filePath in affectedFilePaths)
        {
            ct.ThrowIfCancellationRequested();
            var err = await ApplyAsync(filePath, template, ct);
            if (err is not null)
                validationErrors.Add(err);
        }

        return new TransformResult(
            DryRun: false,
            TotalMatches: total,
            FilesAffected: filesAffected,
            Returned: page.Count,
            Offset: offset,
            HasMore: offset + page.Count < total,
            Matches: page,
            GitWarning: gitWarning,
            ValidationError: validationErrors.Count > 0 ? string.Join("; ", validationErrors) : null,
            Error: null);
    }

    // ─── Match collection ─────────────────────────────────────────────────────

    private static async Task<List<TransformMatch>> FindMatchesAsync(
        string filePath, PatternTemplate template, CancellationToken ct)
    {
        var source = await File.ReadAllTextAsync(filePath, ct);
        var root = await CSharpSyntaxTree
            .ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), filePath)
            .GetRootAsync(ct);

        var matches = CollectNonNestedMatches(root, template);

        var result = new List<TransformMatch>(matches.Count);
        foreach (var (node, bindings) in matches)
        {
            var substituted = PatternSubstitutor.Substitute(template.ToNode, bindings);
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            result.Add(new TransformMatch(
                File: filePath,
                Line: line,
                Original: TokenOptimizer.StripIndentation(node.ToString()),
                Replacement: TokenOptimizer.StripIndentation(substituted.ToString())));
        }
        return result;
    }

    // ─── Application ──────────────────────────────────────────────────────────

    private async Task<string?> ApplyAsync(string filePath, PatternTemplate template, CancellationToken ct)
    {
        var source = await File.ReadAllTextAsync(filePath, ct);
        var root = await CSharpSyntaxTree
            .ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), filePath)
            .GetRootAsync(ct);

        var matches = CollectNonNestedMatches(root, template);
        if (matches.Count == 0) return null;

        // Build span → replacement map (spans are unique within a tree)
        var spanToReplacement = new Dictionary<TextSpan, SyntaxNode>(matches.Count);
        foreach (var (node, bindings) in matches)
        {
            var replacement = PatternSubstitutor.Substitute(template.ToNode, bindings)
                .WithLeadingTrivia(node.GetLeadingTrivia())
                .WithTrailingTrivia(node.GetTrailingTrivia());
            spanToReplacement[node.Span] = replacement;
        }

        var newRoot = root.ReplaceNodes(
            matches.Select(m => m.Node),
            (original, _) => spanToReplacement.TryGetValue(original.Span, out var r) ? r : original);

        await File.WriteAllTextAsync(filePath, newRoot.ToFullString(), ct);
        workspaceManager.Invalidate(filePath);

        var errors = newRoot.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        return errors.Count > 0
            ? $"{errors.Count} syntax error(s) in {Path.GetFileName(filePath)}: " +
              string.Join(", ", errors.Take(3).Select(e =>
                  $"{e.Id} at line {e.Location.GetLineSpan().StartLinePosition.Line + 1}"))
            : null;
    }

    // ─── Non-nested tree walk ─────────────────────────────────────────────────

    /// <summary>
    /// Walks the tree top-down, collecting matching nodes.
    /// When a node matches the pattern, its subtree is not recursed (non-nested matching).
    /// </summary>
    private static List<(SyntaxNode Node, IReadOnlyDictionary<string, SyntaxNode> Bindings)>
        CollectNonNestedMatches(SyntaxNode root, PatternTemplate template)
    {
        var result = new List<(SyntaxNode, IReadOnlyDictionary<string, SyntaxNode>)>();
        CollectImpl(root, template, result);
        return result;
    }

    private static void CollectImpl(
        SyntaxNode node,
        PatternTemplate template,
        List<(SyntaxNode, IReadOnlyDictionary<string, SyntaxNode>)> result)
    {
        bool isCandidate = template.IsStatement
            ? node is StatementSyntax
            : node is ExpressionSyntax;

        if (isCandidate)
        {
            var bindings = PatternMatcher.Match(template.FromNode, node);
            if (bindings is not null)
            {
                result.Add((node, bindings));
                return; // Don't recurse — prevents nested/overlapping matches
            }
        }

        foreach (var child in node.ChildNodes())
            CollectImpl(child, template, result);
    }

    // ─── Git check ────────────────────────────────────────────────────────────

    private static async Task<string?> CheckGitAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        if (files.Count == 0) return null;
        var dir = Path.GetDirectoryName(files[0])!;
        var result = await ProcessRunner.RunAsync("git", ["status", "--porcelain", "."], dir, ct);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Stdout))
            return null;
        return "Uncommitted changes detected. Consider committing before applying transforms.";
    }
}
