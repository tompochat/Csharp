using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class InspectTool(SyntaxInspector syntaxInspector)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "inspect")]
    [Description(
        "Show the Roslyn syntax tree node at a given line in a C# file. " +
        "Use this to understand code structure before constructing a transform pattern. " +
        "showTypes attempts type resolution (requires project context for full accuracy). " +
        "fullTree expands children to depth 5 instead of the default depth 2.")]
    public async Task<string> InspectAsync(
        [Description("Path to the .cs file.")] string file,
        [Description("1-based line number to inspect.")] int line,
        [Description("If true, attempt to resolve types and symbol info (best-effort for single files).")] bool showTypes = false,
        [Description("If true, expand the syntax tree to full depth (default is 2 levels).")] bool fullTree = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await syntaxInspector.InspectLineAsync(
                file, line, showTypes, fullTree, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
