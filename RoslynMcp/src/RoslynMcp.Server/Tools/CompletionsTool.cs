using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class CompletionsTool(CompletionService completionService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "get_completions")]
    [Description(
        "Returns members (methods, properties, fields) of a C# type, including NuGet and framework types. " +
        "Provide typeName for type lookup or line+column for position-based resolution. " +
        "Use to verify API surfaces before writing code. Requires a .cs file for workspace discovery.")]
    public async Task<string> GetCompletionsAsync(
        [Description("A .cs file inside the project — used to auto-discover the solution.")] string file,
        [Description("Type name to inspect, e.g. 'HttpClient', 'IServiceCollection'. Mutually exclusive with line+column.")] string? typeName = null,
        [Description("1-based line number for position-based type resolution.")] int? line = null,
        [Description("1-based column number for position-based type resolution.")] int? column = null,
        [Description("Filter: 'methods' | 'properties' | 'fields' | 'events' | 'all'. Default: 'all'.")] string filter = "all",
        [Description("Include inherited members. Default: true.")] bool includeInherited = true,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await completionService.GetCompletionsAsync(
                file, typeName, line, column, filter, includeInherited, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                error = ex.Message,
                errorCode = "unhandled_completion_error",
                innerError = WorkspaceLoadException.FlattenExceptionMessages(ex),
                exceptionDetail = ex.ToString(),
                msbuildPath = MsBuildRegistrationState.SelectedPath,
                msbuildSource = MsBuildRegistrationState.SelectionSource,
                msbuildVersion = MsBuildRegistrationState.SelectedVersion,
                hint = "Try setting ROSLYN_MCP_MSBUILD_PATH to a known-good SDK or MSBuild folder and rerun the tool.",
                serverVersion = ServerRuntimeInfo.ServerVersion,
                serverProcessId = ServerRuntimeInfo.ProcessId,
                serverStartedAtUtc = ServerRuntimeInfo.StartedAtUtc
            }, JsonOptions);
        }
    }
}
