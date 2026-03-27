using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class TransformTool(TransformService transformService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "transform")]
    [Description(
        "AST-aware structural search-and-replace across C# files. " +
        "Use {placeholder} wildcards in 'from'/'to' patterns (e.g. from='{obj}.GetById({id})' to='{obj}.FindByIdAsync({id})'). " +
        "Each {placeholder} binds a single expression. Use dryRun=true to preview. Accepts glob patterns for file.")]
    public async Task<string> TransformAsync(
        [Description("Path or glob pattern targeting the C# file(s), e.g. 'src/**/*.cs'.")] string file,
        [Description("C# pattern to find, with {placeholder} wildcards. E.g. '{obj}.GetById({id})'.")] string from,
        [Description("Replacement pattern using the same {placeholder} names. E.g. '{obj}.FindByIdAsync({id})'.")] string to,
        [Description("If true, return matches without modifying files. Default: false.")] bool dryRun = false,
        [Description("Maximum results per page. Default: 20.")] int maxResults = 20,
        [Description("Number of results to skip. Default: 0.")] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await transformService.TransformAsync(
                file, from, to, dryRun, maxResults, offset, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
