using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class DiagnosticsService(WorkspaceManager workspaceManager)
{
    private static readonly JsonSerializerOptions FormatReportOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Gets diagnostics for a C# file, with optional filtering by severity and diagnostic ID.
    /// CS* diagnostics come from Roslyn's parser/compiler; IDE*/CA* come from dotnet format.
    /// </summary>
    public async Task<DiagnosticsResult> GetDiagnosticsAsync(
        string filePath,
        string? severity = null,
        string? diagnosticId = null,
        int maxResults = 20,
        int offset = 0,
        CancellationToken ct = default)
    {
        var fullPath = WorkspaceDiscovery.ValidateCsFile(filePath);
        var allDiagnostics = new List<DiagnosticItem>();

        // Decide which source(s) to query based on the diagnostic ID prefix.
        bool wantRoslyn = diagnosticId is null
            || diagnosticId.StartsWith("CS", StringComparison.OrdinalIgnoreCase)
            || diagnosticId.StartsWith("BC", StringComparison.OrdinalIgnoreCase);

        bool wantDotnetFormat = diagnosticId is null
            || diagnosticId.StartsWith("IDE", StringComparison.OrdinalIgnoreCase)
            || diagnosticId.StartsWith("CA", StringComparison.OrdinalIgnoreCase);

        if (wantRoslyn)
        {
            var roslynDiags = await GetRoslynDiagnosticsAsync(fullPath, ct);
            allDiagnostics.AddRange(roslynDiags);
        }

        if (wantDotnetFormat)
        {
            var formatDiags = await GetDotnetFormatDiagnosticsAsync(fullPath, diagnosticId, ct);
            allDiagnostics.AddRange(formatDiags);
        }

        // Apply severity filter
        if (severity is not null)
        {
            allDiagnostics = allDiagnostics
                .Where(d => d.Severity.Equals(severity, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Apply diagnostic ID filter (for Roslyn diagnostics not already filtered at source)
        if (diagnosticId is not null)
        {
            allDiagnostics = allDiagnostics
                .Where(d => d.Id.Equals(diagnosticId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Sort by line number for consistent ordering
        allDiagnostics.Sort((a, b) => a.Location.Line.CompareTo(b.Location.Line));

        var total = allDiagnostics.Count;
        var page = allDiagnostics.Skip(offset).Take(maxResults).ToList();

        return new DiagnosticsResult(
            Total: total,
            Returned: page.Count,
            Offset: offset,
            HasMore: offset + page.Count < total,
            Diagnostics: page);
    }

    private async Task<IEnumerable<DiagnosticItem>> GetRoslynDiagnosticsAsync(
        string fullPath, CancellationToken ct)
    {
        var projectOrSln = WorkspaceDiscovery.FindNearestProjectOrSolution(fullPath);
        if (projectOrSln is not null)
        {
            try
            {
                return await GetRoslynDiagnosticsViaMSBuildAsync(fullPath, projectOrSln, ct);
            }
            catch
            {
                // Fall through to single-file compilation
            }
        }

        var (tree, compilation) = await workspaceManager.GetSingleFileCompilationAsync(fullPath, ct);
        var syntaxDiags = tree.GetDiagnostics(ct);
        var model = compilation.GetSemanticModel(tree);
        var semanticDiags = model.GetDiagnostics(cancellationToken: ct);

        return syntaxDiags.Concat(semanticDiags)
            .Where(d => d.Severity != DiagnosticSeverity.Hidden)
            .Select(ToItem);
    }

    private async Task<IEnumerable<DiagnosticItem>> GetRoslynDiagnosticsViaMSBuildAsync(
        string fullPath, string projectOrSln, CancellationToken ct)
    {
        var (solution, _) = await workspaceManager.GetOrLoadSolutionAsync(projectOrSln, ct);

        var normalizedPath = Path.GetFullPath(fullPath);
        Document? document = null;
        foreach (var docId in solution.GetDocumentIdsWithFilePath(normalizedPath))
        {
            document = solution.GetDocument(docId);
            if (document is not null) break;
        }

        if (document is null)
        {
            var (tree, compilation) = await workspaceManager.GetSingleFileCompilationAsync(fullPath, ct);
            var syntaxDiags = tree.GetDiagnostics(ct);
            var model = compilation.GetSemanticModel(tree);
            var semanticDiags = model.GetDiagnostics(cancellationToken: ct);
            return syntaxDiags.Concat(semanticDiags)
                .Where(d => d.Severity != DiagnosticSeverity.Hidden)
                .Select(ToItem);
        }

        var semanticModel = await document.GetSemanticModelAsync(ct);
        if (semanticModel is null)
            return [];

        return semanticModel.GetDiagnostics(cancellationToken: ct)
            .Where(d => d.Severity != DiagnosticSeverity.Hidden)
            .Select(ToItem);
    }

    private async Task<IEnumerable<DiagnosticItem>> GetDotnetFormatDiagnosticsAsync(
        string fullPath, string? diagnosticId, CancellationToken ct)
    {
        var projectPath = WorkspaceDiscovery.FindNearestProjectOrSolution(fullPath);
        if (projectPath is null)
            return []; // No project context — skip dotnet format

        var tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var args = new List<string> { "format", projectPath, "--verify-no-changes" };
            if (diagnosticId is not null)
                args.AddRange(["--diagnostics", diagnosticId]);
            args.AddRange(["--include", fullPath, "--report", tempDir]);

            // dotnet format exits with code 2 when changes would be made, 0 when clean.
            // Exit code 1 means an error occurred.
            var result = await ProcessRunner.RunAsync("dotnet", args, ct: ct);
            if (result.ExitCode == 1)
                return []; // dotnet format error — skip silently for now

            var reportPath = Path.Combine(tempDir, "format-report.json");
            if (!File.Exists(reportPath))
                return [];

            var json = await File.ReadAllTextAsync(reportPath, ct);
            var report = JsonSerializer.Deserialize<FormatReportEntry[]>(json, FormatReportOptions);
            if (report is null)
                return [];

            return report
                .Where(e => string.Equals(
                    Path.GetFullPath(e.Document ?? ""),
                    Path.GetFullPath(fullPath),
                    StringComparison.OrdinalIgnoreCase))
                .SelectMany(e => e.FileChanges ?? [])
                .Select(change => new DiagnosticItem(
                    Id: change.DiagnosticId ?? "IDE",
                    Message: change.FormatDescription ?? "Style fix available",
                    Severity: "suggestion",
                    Location: new DiagnosticLocation(change.LineNumber, change.CharNumber),
                    FixAvailable: true));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private static DiagnosticItem ToItem(Diagnostic d)
    {
        var span = d.Location.GetLineSpan();
        var severity = d.Severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            DiagnosticSeverity.Info => "suggestion",
            _ => "hidden",
        };

        return new DiagnosticItem(
            Id: d.Id,
            Message: d.GetMessage(),
            Severity: severity,
            Location: new DiagnosticLocation(
                Line: span.StartLinePosition.Line + 1,
                Column: span.StartLinePosition.Character + 1),
            FixAvailable: false); // Roslyn code fix availability requires CodeFixProvider lookup (Phase 3)
    }

    // dotnet format report deserialization models
    private sealed record FormatReportEntry(
        [property: JsonPropertyName("Document")] string? Document,
        [property: JsonPropertyName("FileChanges")] List<FormatFileChange>? FileChanges);

    private sealed record FormatFileChange(
        [property: JsonPropertyName("LineNumber")] int LineNumber,
        [property: JsonPropertyName("CharNumber")] int CharNumber,
        [property: JsonPropertyName("DiagnosticId")] string? DiagnosticId,
        [property: JsonPropertyName("FormatDescription")] string? FormatDescription);
}
