using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class DiagnosticsTool(DiagnosticsService diagnosticsService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "diagnostics")]
    [Description(
        "Returns compiler errors (CS*) and style issues (IDE*/CA*) for a C# file. " +
        "Use to discover diagnostic IDs for apply_fix. Requires a .cs file inside a project.")]
    public async Task<string> DiagnoseAsync(
        [Description("Path to the .cs file to analyze.")] string file,
        [Description("Optional severity filter: 'error', 'warning', or 'suggestion'.")] string? severity = null,
        [Description("Optional diagnostic ID filter, e.g. 'IDE0008', 'CS0117', 'CA1822'.")] string? diagnosticId = null,
        [Description("Maximum number of results to return (default 20).")] int maxResults = 20,
        [Description("Number of results to skip for pagination (default 0).")] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await diagnosticsService.GetDiagnosticsAsync(
                file, severity, diagnosticId, maxResults, offset, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
