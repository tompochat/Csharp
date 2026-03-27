using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class FindReferencesTool(ReferenceFinder referenceFinder)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "find_references")]
    [Description(
        "Finds all usages of a C# symbol across a solution using Roslyn semantic analysis. " +
        "Supports partial names. Kinds: references, callers, implementations, overrides, derived. " +
        "First call loads MSBuildWorkspace (~10-30s); subsequent calls use cache.")]
    public async Task<string> FindReferencesAsync(
        [Description("Partial or full symbol name, e.g. 'GetById', 'UserService.GetById'.")] string symbol,
        [Description("Reference kind: 'references' | 'callers' | 'implementations' | 'overrides' | 'derived'. Default: 'references'.")] string kind = "references",
        [Description("Search scope: 'solution' | 'project' | 'file'. Default: 'solution'.")] string scope = "solution",
        [Description("A .cs file near the code — used to auto-discover the project/solution.")] string? file = null,
        [Description("Maximum number of results per page (default 20).")] int maxResults = 20,
        [Description("Number of results to skip (default 0).")] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await referenceFinder.FindReferencesAsync(
                symbol, kind, scope, file, maxResults, offset, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
