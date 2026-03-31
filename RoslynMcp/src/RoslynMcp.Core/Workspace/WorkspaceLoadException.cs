using System.Text;

namespace RoslynMcp.Core.Workspace;

public sealed class WorkspaceLoadException : Exception
{
    public WorkspaceLoadException(
        string projectOrSolutionPath,
        string message,
        string errorCode,
        Exception originalException,
        string? exceptionDetail,
        IReadOnlyList<string> workspaceDiagnostics,
        string? msbuildPath,
        string? msbuildSource,
        string? msbuildVersion)
        : base(message, originalException)
    {
        ProjectOrSolutionPath = projectOrSolutionPath;
        ErrorCode = errorCode;
        ExceptionDetail = exceptionDetail;
        WorkspaceDiagnostics = workspaceDiagnostics;
        MsBuildPath = msbuildPath;
        MsBuildSource = msbuildSource;
        MsBuildVersion = msbuildVersion;
        InnerError = FlattenExceptionMessages(originalException);
    }

    public string ProjectOrSolutionPath { get; }
    public string ErrorCode { get; }
    public string? InnerError { get; }
    public string? ExceptionDetail { get; }
    public IReadOnlyList<string> WorkspaceDiagnostics { get; }
    public string? MsBuildPath { get; }
    public string? MsBuildSource { get; }
    public string? MsBuildVersion { get; }

    public static WorkspaceLoadException Wrap(
        string projectOrSolutionPath,
        Exception ex,
        IReadOnlyList<string>? workspaceDiagnostics = null)
    {
        var errorCode = ex switch
        {
            TypeInitializationException => "msbuild_init_failed",
            InvalidOperationException => "workspace_open_failed",
            _ => "workspace_load_failed",
        };

        var message =
            $"Failed to load MSBuild workspace for '{projectOrSolutionPath}'. " +
            "This usually means the selected MSBuild/SDK installation is incompatible with the project or missing required components.";

        return new WorkspaceLoadException(
            projectOrSolutionPath,
            message,
            errorCode,
            ex,
            ex.ToString(),
            workspaceDiagnostics ?? [],
            MsBuildRegistrationState.SelectedPath,
            MsBuildRegistrationState.SelectionSource,
            MsBuildRegistrationState.SelectedVersion);
    }

    public static string FlattenExceptionMessages(Exception ex)
    {
        var parts = new List<string>();
        var current = ex;
        while (current is not null)
        {
            parts.Add($"{current.GetType().Name}: {current.Message}");
            current = current.InnerException!;
        }

        return string.Join(" --> ", parts);
    }

    public string GetGuidance()
    {
        var builder = new StringBuilder(
            "Try pinning a known-good SDK/MSBuild path with ROSLYN_MCP_MSBUILD_PATH, verify the required Visual Studio Build Tools or targeting packs are installed, and compare behavior under .NET 8 or .NET 9 SDK.");

        if (!string.IsNullOrWhiteSpace(MsBuildPath))
            builder.Append($" Current selection: {MsBuildPath}.");

        return builder.ToString();
    }
}
