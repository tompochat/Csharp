namespace RoslynMcp.Core.Models;

public sealed record VerifyBuildResult(
    bool Success,
    int ErrorCount,
    int WarningCount,
    string ProjectPath,
    IReadOnlyList<BuildDiagnostic> Errors,
    IReadOnlyList<BuildDiagnostic> Warnings,
    /// <summary>Non-null when the service itself failed (e.g. file not found, no project).</summary>
    string? Error);

public sealed record BuildDiagnostic(
    string File,
    int Line,
    int Column,
    string Severity,
    string Code,
    string Message);
