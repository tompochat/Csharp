using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class VerifyBuildTool(VerifyBuildService verifyBuildService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "verify_build")]
    [Description(
        "Runs 'dotnet build' on the C# project and returns all errors and warnings. " +
        "Use after applying fixes or transforms to verify correctness. " +
        "Accepts a .cs file (project auto-discovered by scanning upward for .csproj/.sln) " +
        "or a direct path to a .csproj or .sln file. " +
        "Returns structured diagnostics with file, line, column, code (e.g. CS0103), and message. " +
        "WARNING: First-time build loads the MSBuild toolchain — expect 10–30s. " +
        "Subsequent calls reuse incremental state and are much faster.")]
    public async Task<string> VerifyBuildAsync(
        [Description("A .cs file path or direct .csproj/.sln path.")] string file,
        [Description("Build configuration: 'Debug' or 'Release'. Default: the project default.")] string? configuration = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await verifyBuildService.VerifyBuildAsync(file, configuration, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
