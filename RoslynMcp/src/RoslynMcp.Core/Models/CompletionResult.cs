namespace RoslynMcp.Core.Models;

public sealed record CompletionResult(
    string? ResolvedType,
    IReadOnlyList<string> BaseTypes,
    CompletionMembers Members,
    int TotalMembers,
    long? WorkspaceLoadMs = null,
    string? Error = null,
    string? ErrorCode = null,
    string? InnerError = null,
    string? ExceptionDetail = null,
    IReadOnlyList<string>? WorkspaceDiagnostics = null,
    string? MsBuildPath = null,
    string? MsBuildSource = null,
    string? MsBuildVersion = null,
    string? Hint = null,
    string? ServerVersion = null,
    int? ServerProcessId = null,
    DateTimeOffset? ServerStartedAtUtc = null)
{
    public static CompletionResult FromError(
        string message,
        string? errorCode = null,
        string? innerError = null,
        string? exceptionDetail = null,
        IReadOnlyList<string>? workspaceDiagnostics = null,
        string? msbuildPath = null,
        string? msbuildSource = null,
        string? msbuildVersion = null,
        string? hint = null,
        string? serverVersion = null,
        int? serverProcessId = null,
        DateTimeOffset? serverStartedAtUtc = null) =>
        new(ResolvedType: null, BaseTypes: [], Members: CompletionMembers.Empty,
            TotalMembers: 0, Error: message, ErrorCode: errorCode, InnerError: innerError,
            ExceptionDetail: exceptionDetail, WorkspaceDiagnostics: workspaceDiagnostics,
            MsBuildPath: msbuildPath, MsBuildSource: msbuildSource, MsBuildVersion: msbuildVersion,
            Hint: hint, ServerVersion: serverVersion, ServerProcessId: serverProcessId,
            ServerStartedAtUtc: serverStartedAtUtc);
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
