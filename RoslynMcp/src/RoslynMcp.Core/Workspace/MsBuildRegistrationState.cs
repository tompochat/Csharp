namespace RoslynMcp.Core.Workspace;

public static class MsBuildRegistrationState
{
    public const string OverridePathEnvVar = "ROSLYN_MCP_MSBUILD_PATH";

    public static string? SelectedPath { get; private set; }
    public static string? SelectionSource { get; private set; }
    public static string? SelectedVersion { get; private set; }

    public static void SetSelection(string path, string source, string? version = null)
    {
        SelectedPath = path;
        SelectionSource = source;
        SelectedVersion = version;
    }

    public static void Clear()
    {
        SelectedPath = null;
        SelectionSource = null;
        SelectedVersion = null;
    }
}
