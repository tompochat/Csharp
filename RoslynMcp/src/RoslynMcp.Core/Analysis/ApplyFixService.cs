using System.IO;
using System.Text;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Microsoft.CodeAnalysis;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class ApplyFixService(WorkspaceManager workspaceManager)
{
    /// <summary>
    /// Applies (or previews) the dotnet-format fix for a specific diagnostic ID on a C# file.
    /// IDE* diagnostics are routed to <c>dotnet format style</c>;
    /// everything else to <c>dotnet format analyzers</c>.
    /// </summary>
    public async Task<ApplyFixResult> ApplyFixAsync(
        string filePath,
        string diagnosticId,
        bool dryRun = false,
        CancellationToken ct = default)
    {
        // 1. Validate file path
        string fullPath;
        try
        {
            fullPath = WorkspaceDiscovery.ValidateCsFile(filePath);
        }
        catch (Exception ex)
        {
            return Error(filePath, dryRun, ex.Message);
        }

        // 2. Find the nearest project or solution
        var projectPath = WorkspaceDiscovery.FindNearestProjectOrSolution(fullPath);
        if (projectPath is null)
            return Error(fullPath, dryRun,
                "Could not find a .csproj or .sln file. Place the file inside a C# project.");

        // 3. Git safety check (non-blocking — returns a warning, not an error)
        var gitWarning = await CheckGitStatusAsync(fullPath, ct);

        // 4. Snapshot the original content so we can diff and (for dryRun) restore
        var originalContent = await File.ReadAllTextAsync(fullPath, ct);

        // 5. Run dotnet format
        var formatResult = await RunDotnetFormatAsync(projectPath, fullPath, diagnosticId, ct);
        if (formatResult.ExitCode == 1)
        {
            // Restore file in case dotnet format partially wrote it before failing
            await TryRestoreAsync(fullPath, originalContent);
            return new ApplyFixResult(
                DryRun: dryRun, FixesApplied: false, ResolvedFile: fullPath,
                Diff: null, GitWarning: gitWarning, ValidationError: null,
                Error: $"dotnet format failed (exit {formatResult.ExitCode}): {formatResult.Stderr.Trim()}");
        }

        // 6. Compute diff
        var newContent = await File.ReadAllTextAsync(fullPath, ct);
        var hasChanges = !string.Equals(originalContent, newContent, StringComparison.Ordinal);
        var diff = hasChanges ? ComputeDiff(originalContent, newContent) : null;

        // 7. dryRun → restore the original file
        if (dryRun && hasChanges)
            await File.WriteAllTextAsync(fullPath, originalContent, ct);

        // 8. Post-fix validation (only for real applies that made changes)
        string? validationError = null;
        if (hasChanges && !dryRun)
        {
            workspaceManager.Invalidate(fullPath);
            validationError = await ValidateSyntaxAsync(fullPath, ct);
        }

        return new ApplyFixResult(
            DryRun: dryRun,
            FixesApplied: hasChanges,
            ResolvedFile: fullPath,
            Diff: diff,
            GitWarning: gitWarning,
            ValidationError: validationError,
            Error: null);
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static ApplyFixResult Error(string file, bool dryRun, string message) =>
        new(DryRun: dryRun, FixesApplied: false, ResolvedFile: file,
            Diff: null, GitWarning: null, ValidationError: null, Error: message);

    private static async Task<string?> CheckGitStatusAsync(string fullPath, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(fullPath)!;
        var result = await ProcessRunner.RunAsync("git", ["status", "--porcelain", fullPath], dir, ct);
        if (result.ExitCode != 0)
            return null; // not a git repo, or git not installed
        var status = result.Stdout.Trim();
        return string.IsNullOrEmpty(status)
            ? null
            : $"Uncommitted changes detected in '{Path.GetFileName(fullPath)}'. Consider committing before applying fixes.";
    }

    private static Task<ProcessResult> RunDotnetFormatAsync(
        string projectPath, string fullPath, string diagnosticId, CancellationToken ct)
    {
        // IDE* → style formatter  |  everything else → analyzers formatter
        var subcommand = diagnosticId.StartsWith("IDE", StringComparison.OrdinalIgnoreCase)
            ? "style"
            : "analyzers";

        var args = new List<string>
        {
            "format", subcommand, projectPath,
            "--diagnostics", diagnosticId,
            "--include", fullPath,
            "--no-restore",
        };

        return ProcessRunner.RunAsync("dotnet", args, ct: ct);
    }

    private static string ComputeDiff(string original, string modified)
    {
        var diff = InlineDiffBuilder.Diff(original, modified);
        var sb = new StringBuilder();
        foreach (var line in diff.Lines)
        {
            var prefix = line.Type switch
            {
                ChangeType.Inserted => "+",
                ChangeType.Deleted => "-",
                _ => " ",
            };
            sb.Append(prefix);
            sb.Append(' ');
            sb.AppendLine(line.Text);
        }
        return TokenOptimizer.Truncate(sb.ToString(), 4000);
  }

    private async Task<string?> ValidateSyntaxAsync(string fullPath, CancellationToken ct)
    {
        try
        {
            var (tree, _) = await workspaceManager.GetSingleFileCompilationAsync(fullPath, ct);
            var errors = tree.GetDiagnostics(ct)
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count == 0) return null;
            return $"{errors.Count} syntax error(s) detected after fix: " +
                   string.Join(", ", errors.Select(e =>
                       $"{e.Id} at line {e.Location.GetLineSpan().StartLinePosition.Line + 1}"));
        }
        catch
        {
            return null; // best-effort
        }
    }

    private static async Task TryRestoreAsync(string path, string content)
    {
        try { await File.WriteAllTextAsync(path, content); } catch { /* best-effort */ }
    }
}
