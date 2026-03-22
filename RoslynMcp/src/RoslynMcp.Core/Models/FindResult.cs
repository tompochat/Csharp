namespace RoslynMcp.Core.Models;

public sealed record FindResult(
    int TotalMatches,
    int Returned,
    int Offset,
    bool HasMore,
    IReadOnlyList<FindMatch> Matches);

public sealed record FindMatch(
    string File,
    int Line,
    string Code,
    IReadOnlyDictionary<string, string>? Captures = null);
