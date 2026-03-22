namespace RoslynMcp.Core.Models;

public sealed record TransformResult(
    bool DryRun,
    int TotalMatches,
    int FilesAffected,
    int Returned,
    int Offset,
    bool HasMore,
    IReadOnlyList<TransformMatch> Matches,
    string? GitWarning,
    string? ValidationError,
    string? Error)
{
    public static TransformResult FromError(string message) =>
        new(DryRun: false, TotalMatches: 0, FilesAffected: 0, Returned: 0, Offset: 0,
            HasMore: false, Matches: [], GitWarning: null, ValidationError: null, Error: message);
}

public sealed record TransformMatch(
    string File,
    int Line,
    /// <summary>Original matched text (leading indentation stripped).</summary>
    string Original,
    /// <summary>Substituted replacement text (leading indentation stripped).</summary>
    string Replacement);
