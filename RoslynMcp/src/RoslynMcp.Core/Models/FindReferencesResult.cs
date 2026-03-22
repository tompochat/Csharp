namespace RoslynMcp.Core.Models;

public sealed record FindReferencesResult(
    string? ResolvedFqn,
    string Kind,
    int TotalReferences,
    int Returned,
    int Offset,
    bool HasMore,
    IReadOnlyList<ReferenceItem> References,
    long? WorkspaceLoadMs = null);

public sealed record ReferenceItem(
    string File,
    int Line,
    string Context);

/// <summary>Returned when the fuzzy symbol match is ambiguous.</summary>
public sealed record AmbiguousSymbolResult(
    string Symbol,
    IReadOnlyList<SymbolCandidate> Candidates);

public sealed record SymbolCandidate(
    string Fqn,
    string Kind);
