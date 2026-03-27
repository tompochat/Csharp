namespace RoslynMcp.Core.Models;

public sealed record RenameResult(
    bool DryRun,
    string? ResolvedSymbol,
    string? NewName,
    IReadOnlyList<string> FilesChanged,
    int TotalLocations,
    string? Diff,
    string? GitWarning,
    string? ValidationError,
    string? Error,
    long? WorkspaceLoadMs = null)
{
    public static RenameResult FromError(string message) =>
        new(DryRun: false, ResolvedSymbol: null, NewName: null, FilesChanged: [],
            TotalLocations: 0, Diff: null, GitWarning: null, ValidationError: null,
            Error: message);
}
