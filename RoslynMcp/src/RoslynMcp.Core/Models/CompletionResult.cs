namespace RoslynMcp.Core.Models;

public sealed record CompletionResult(
    string? ResolvedType,
    IReadOnlyList<string> BaseTypes,
    CompletionMembers Members,
    int TotalMembers,
    long? WorkspaceLoadMs = null,
    string? Error = null)
{
    public static CompletionResult FromError(string message) =>
        new(ResolvedType: null, BaseTypes: [], Members: CompletionMembers.Empty,
            TotalMembers: 0, Error: message);
}

public sealed record CompletionMembers(
    IReadOnlyList<string> Methods,
    IReadOnlyList<string> Properties,
    IReadOnlyList<string> Fields,
    IReadOnlyList<string> Events)
{
    public static CompletionMembers Empty { get; } = new([], [], [], []);
}

public sealed record CompletionCandidatesResult(
    string TypeName,
    IReadOnlyList<SymbolCandidate> Candidates);
