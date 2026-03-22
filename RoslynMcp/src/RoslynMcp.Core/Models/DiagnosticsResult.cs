namespace RoslynMcp.Core.Models;

public sealed record DiagnosticsResult(
    int Total,
    int Returned,
    int Offset,
    bool HasMore,
    IReadOnlyList<DiagnosticItem> Diagnostics);

public sealed record DiagnosticItem(
    string Id,
    string Message,
    string Severity,
    DiagnosticLocation Location,
    bool FixAvailable);

public sealed record DiagnosticLocation(int Line, int Column);
