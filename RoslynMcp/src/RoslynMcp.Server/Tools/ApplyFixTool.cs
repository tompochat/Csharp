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
        "Apply a code style or analyzer fix to a C# file. " +
        "Use the 'diagnostics' tool first to identify fixable issues. " +
        "IDE* rules (e.g. IDE0001, IDE0008) are applied via 'dotnet format style'. " +
        "CA* and other analyzer rules (e.g. CA1822) are applied via 'dotnet format analyzers'. " +
        "Set dryRun=true to preview the diff without modifying the file. " +
        "The response includes a +/- diff of all changed lines, a git warning if the file has " +
        "uncommitted changes, and a post-fix syntax validation result. " +
        "WARNING: Only one diagnostic ID is applied per call. For multiple issues, call repeatedly.")]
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
