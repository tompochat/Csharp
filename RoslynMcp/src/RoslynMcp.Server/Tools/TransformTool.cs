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
        "Pattern-based search-and-replace across C# files using AST-aware structural matching. " +
        "Finds all occurrences of a C# expression or statement matching the 'from' pattern, " +
        "then rewrites them using the 'to' pattern. " +
        "'from' and 'to' are valid C# with {placeholder} wildcards that bind to any expression. " +
        "Examples: from='{obj}.GetById({id})' to='{obj}.FindByIdAsync({id})'. " +
        "         from='new {Type}({arg})' to='Create<{Type}>({arg})'. " +
        "         from='return {x} ?? {y}' to='return {x} ?? throw new InvalidOperationException()'. " +
        "Limitation: {placeholder} binds to a single expression — it cannot match " +
        "variable-length argument lists or identifier tokens (variable/method names). " +
        "Set dryRun=true to preview all matches without writing any files. " +
        "The 'file' parameter accepts a path or a glob pattern (e.g. 'src/**/*.cs'). " +
        "Results are paginated; totalMatches always reflects the full count across all files. " +
        "A git safety warning is included when uncommitted changes are detected.")]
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
