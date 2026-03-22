namespace RoslynMcp.Core.Models;

public sealed record ApplyFixResult(
    /// <summary>True if this was a preview run (file not modified).</summary>
    bool DryRun,
    /// <summary>True if dotnet format made (or would make, in dryRun) at least one change.</summary>
    bool FixesApplied,
    /// <summary>Absolute path of the file that was targeted.</summary>
    string ResolvedFile,
    /// <summary>Unified-style diff showing changed lines (null when no changes).</summary>
    string? Diff,
    /// <summary>Non-null when the file had uncommitted git changes before the fix was applied.</summary>
    string? GitWarning,
    /// <summary>Non-null when post-fix syntax validation detected new errors in the file.</summary>
    string? ValidationError,
    /// <summary>Non-null when the operation could not be completed.</summary>
    string? Error);
