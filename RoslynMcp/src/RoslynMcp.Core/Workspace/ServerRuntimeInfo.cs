using System.Reflection;

namespace RoslynMcp.Core.Workspace;

public static class ServerRuntimeInfo
{
    public static string? ServerVersion { get; private set; }
    public static int? ProcessId { get; private set; }
    public static DateTimeOffset? StartedAtUtc { get; private set; }

    public static void InitializeFromEntryAssembly()
    {
        var assembly = Assembly.GetEntryAssembly();
        ServerVersion =
            assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
            assembly?.GetName().Version?.ToString() ??
            "unknown";
        ProcessId = Environment.ProcessId;
        StartedAtUtc = DateTimeOffset.UtcNow;
    }
}
