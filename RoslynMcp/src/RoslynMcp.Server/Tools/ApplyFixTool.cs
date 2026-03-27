using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class ApplyFixTool(ApplyFixService applyFixService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "apply_fix")]
    [Description(
        "Applies a code style/analyzer fix (IDE*/CA*) to a C# file via dotnet format. " +
        "Use 'diagnostics' first to find the diagnostic ID. One ID per call. Use dryRun=true to preview.")]
    public async Task<string> ApplyFixAsync(
        [Description("Absolute path to the .cs file to fix.")] string file,
        [Description("Diagnostic ID to fix, e.g. 'IDE0008', 'IDE0055', 'CA1822'.")] string diagnosticId,
        [Description("If true, compute and return the diff without modifying the file. Default: false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await applyFixService.ApplyFixAsync(file, diagnosticId, dryRun, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
