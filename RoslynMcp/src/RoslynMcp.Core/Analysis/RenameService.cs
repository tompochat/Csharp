using System.IO;
using System.Text;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Rename;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class RenameService(WorkspaceManager workspaceManager, FqnFuzzyMatcher fuzzyMatcher)
{
    public async Task<object> RenameAsync(
        string symbolName,
        string newName,
        string? hintFile = null,
        bool dryRun = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(symbolName))
            return RenameResult.FromError("'symbol' is required.");
        if (string.IsNullOrWhiteSpace(newName))
            return RenameResult.FromError("'newName' is required.");

        var searchRoot = hintFile is not null
            ? WorkspaceDiscovery.FindNearestProjectOrSolution(hintFile)
            : WorkspaceDiscovery.FindNearestProjectOrSolution(
                Directory.GetCurrentDirectory() + "/_.cs");

        if (searchRoot is null)
            return RenameResult.FromError(
                "Could not find a .csproj or .sln file. Provide a 'file' parameter near the code.");

        var (solution, loadMs) = await workspaceManager.GetOrLoadSolutionAsync(searchRoot, ct);

        var matchResult = await fuzzyMatcher.ResolveAsync(symbolName, solution, ct);

        if (matchResult.IsNotFound)
            return RenameResult.FromError(matchResult.ErrorMessage!);

        if (matchResult.IsAmbiguous)
            return matchResult.Ambiguous!;

        var symbol = matchResult.Symbol!;
        var resolvedFqn = symbol.ToDisplayString();

        Solution newSolution;
        try
        {
            newSolution = await Renamer.RenameSymbolAsync(
                solution, symbol, new SymbolRenameOptions(), newName, ct);
        }
        catch (Exception ex)
        {
            return RenameResult.FromError($"Rename failed: {ex.Message}");
        }

        var changes = newSolution.GetChanges(solution);
        var changedFiles = new List<string>();
        var changedDocs = new List<(DocumentId Id, Document OldDoc, Document NewDoc)>();
        int totalLocations = 0;

        foreach (var projectChange in changes.GetProjectChanges())
        {
            foreach (var docId in projectChange.GetChangedDocuments())
            {
                var oldDoc = solution.GetDocument(docId);
                var newDoc = newSolution.GetDocument(docId);
                if (oldDoc?.FilePath is null || newDoc is null) continue;
                changedFiles.Add(oldDoc.FilePath);
                changedDocs.Add((docId, oldDoc, newDoc));
            }
        }

        if (changedFiles.Count == 0)
            return new RenameResult(
                DryRun: dryRun, ResolvedSymbol: resolvedFqn, NewName: newName,
                FilesChanged: [], TotalLocations: 0, Diff: null,
                GitWarning: null, ValidationError: null, Error: null,
                WorkspaceLoadMs: loadMs > 0 ? loadMs : null);

        var diffSb = new StringBuilder();
        foreach (var (_, oldDoc, newDoc) in changedDocs)
        {
            var oldText = (await oldDoc.GetTextAsync(ct)).ToString();
            var newText = (await newDoc.GetTextAsync(ct)).ToString();
            var diff = InlineDiffBuilder.Diff(oldText, newText);

            int fileLocations = 0;
            foreach (var diffLine in diff.Lines)
            {
                var prefix = diffLine.Type switch
                {
                    ChangeType.Inserted => "+",
                    ChangeType.Deleted => "-",
                    _ => " ",
                };
                if (diffLine.Type is ChangeType.Inserted)
                    fileLocations++;
                diffSb.Append(prefix).Append(' ').AppendLine(diffLine.Text);
            }
            totalLocations += fileLocations;
        }

        var fullDiff = TokenOptimizer.Truncate(diffSb.ToString(), 4000);

        var gitWarning = await CheckGitAsync(changedFiles, ct);

        if (dryRun)
        {
            return new RenameResult(
                DryRun: true, ResolvedSymbol: resolvedFqn, NewName: newName,
                FilesChanged: changedFiles, TotalLocations: totalLocations,
                Diff: fullDiff, GitWarning: gitWarning, ValidationError: null,
                Error: null, WorkspaceLoadMs: loadMs > 0 ? loadMs : null);
        }

        foreach (var (_, _, newDoc) in changedDocs)
        {
            if (newDoc.FilePath is null) continue;
            var text = await newDoc.GetTextAsync(ct);
            await File.WriteAllTextAsync(newDoc.FilePath, text.ToString(), ct);
        }

        await workspaceManager.RefreshSolutionAsync(searchRoot, ct);

        var validationErrors = new List<string>();
        foreach (var filePath in changedFiles)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (tree, _) = await workspaceManager.GetSingleFileCompilationAsync(filePath, ct);
                var errors = tree.GetDiagnostics(ct)
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .ToList();
                if (errors.Count > 0)
                    validationErrors.Add(
                        $"{Path.GetFileName(filePath)}: {errors.Count} syntax error(s)");
            }
            catch { }
        }

        return new RenameResult(
            DryRun: false, ResolvedSymbol: resolvedFqn, NewName: newName,
            FilesChanged: changedFiles, TotalLocations: totalLocations,
            Diff: fullDiff, GitWarning: gitWarning,
            ValidationError: validationErrors.Count > 0
                ? string.Join("; ", validationErrors) : null,
            Error: null, WorkspaceLoadMs: loadMs > 0 ? loadMs : null);
    }

    private static async Task<string?> CheckGitAsync(List<string> files, CancellationToken ct)
    {
        if (files.Count == 0) return null;
        var dir = Path.GetDirectoryName(files[0])!;
        var result = await ProcessRunner.RunAsync("git", ["status", "--porcelain", "."], dir, ct);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Stdout))
            return null;
        return "Uncommitted changes detected. Consider committing before applying renames.";
    }
}
