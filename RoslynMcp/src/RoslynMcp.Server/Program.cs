using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Build.Locator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tools;

// MSBuildLocator must be registered BEFORE MSBuildWorkspace is first instantiated.
// It redirects MSBuild assembly loads to the installed .NET SDK's copy of MSBuild,
// preventing conflicts with any MSBuild DLLs that might be in the output directory.
if (!MSBuildLocator.IsRegistered)
    RegisterMsBuild();

// MCP stdio servers must not write to stdout (it's the MCP transport channel).
// Redirect all console output to stderr so logs don't corrupt the JSON-RPC stream.
Console.SetOut(Console.Error);

var builder = Host.CreateApplicationBuilder(args);

// Suppress framework startup noise on stdio
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddConsole(opts => opts.LogToStandardErrorThreshold = LogLevel.Warning);

// Register Core services
builder.Services.AddSingleton<WorkspaceManager>();
builder.Services.AddSingleton<FqnFuzzyMatcher>();
builder.Services.AddSingleton<DiagnosticsService>();
builder.Services.AddSingleton<ReferenceFinder>();
builder.Services.AddSingleton<ApplyFixService>();
builder.Services.AddSingleton<TransformService>();
builder.Services.AddSingleton<CompletionService>();
builder.Services.AddSingleton<RenameService>();

// Register MCP server with stdio transport — 6 semantic tools
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<DiagnosticsTool>()
    .WithTools<FindReferencesTool>()
    .WithTools<ApplyFixTool>()
    .WithTools<TransformTool>()
    .WithTools<CompletionsTool>()
    .WithTools<RenameTool>();

await builder.Build().RunAsync();

// ─── MSBuild registration ─────────────────────────────────────────────────────

static void RegisterMsBuild()
{
    // Primary: let MSBuildLocator auto-detect (works for VS and most SDK versions).
    var instances = MSBuildLocator.QueryVisualStudioInstances().ToList();
    if (instances.Count > 0)
    {
        MSBuildLocator.RegisterInstance(instances.OrderByDescending(i => i.Version).First());
        return;
    }

    // Fallback: MSBuildLocator 1.x doesn't enumerate SDK versions newer than it was
    // built against (e.g. .NET 10 on MSBuildLocator 1.11). Find the SDK path by
    // running `dotnet --list-sdks` and picking the highest installed version.
    var sdkPath = FindHighestDotnetSdkPath();
    if (sdkPath is not null)
    {
        MSBuildLocator.RegisterMSBuildPath(sdkPath);
        return;
    }

    throw new InvalidOperationException(
        "No MSBuild installation found. " +
        "Ensure the .NET SDK is installed and 'dotnet' is accessible in PATH.");
}

static string? FindHighestDotnetSdkPath()
{
    try
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "--list-sdks",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (proc is null) return null;

        var output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();

        // Each line: "9.0.101 [C:\Program Files\dotnet\sdk]"
        var sdkPaths = Regex.Matches(output, @"^([\d\.]+)\s+\[(.+?)\]", RegexOptions.Multiline)
            .Select(m => Path.Combine(m.Groups[2].Value.Trim(), m.Groups[1].Value.Trim()))
            .Where(Directory.Exists)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return sdkPaths.FirstOrDefault();
    }
    catch
    {
        return null;
    }
}
