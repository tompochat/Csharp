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
    MSBuildLocator.RegisterDefaults();

// MCP stdio servers must not write to stdout (it's the MCP transport channel).
// Redirect all console output to stderr so logs don't corrupt the JSON-RPC stream.
Console.SetOut(Console.Error);

var builder = Host.CreateApplicationBuilder(args);

// Suppress framework startup noise on stdio
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddConsole(opts => opts.LogToStandardErrorThreshold = LogLevel.Warning);

// Register Core services
builder.Services.AddSingleton<WorkspaceManager>();
builder.Services.AddSingleton<DiagnosticsService>();
builder.Services.AddSingleton<SyntaxInspector>();
builder.Services.AddSingleton<PatternFinder>();
builder.Services.AddSingleton<FqnFuzzyMatcher>();
builder.Services.AddSingleton<ReferenceFinder>();
builder.Services.AddSingleton<ApplyFixService>();
builder.Services.AddSingleton<TransformService>();
builder.Services.AddSingleton<VerifyBuildService>();

// Register MCP server with stdio transport and all tools
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<DiagnosticsTool>()
    .WithTools<InspectTool>()
    .WithTools<FindTool>()
    .WithTools<FindReferencesTool>()
    .WithTools<ApplyFixTool>()
    .WithTools<TransformTool>()
    .WithTools<VerifyBuildTool>();

await builder.Build().RunAsync();
