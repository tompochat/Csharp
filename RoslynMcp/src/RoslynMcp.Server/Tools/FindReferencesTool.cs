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
        "Find all usages of a symbol (method, class, property, field) across a solution. " +
        "Supports fuzzy/partial names — 'GetById' resolves to 'MyApp.Services.UserService.GetById(int)'. " +
        "If the name is ambiguous, returns candidates for clarification. " +
        "Kinds: 'references' (all usages), 'callers' (call sites), 'implementations' (interface impls), " +
        "'overrides' (method overrides), 'derived' (subclasses/implementing types). " +
        "Provide a 'file' near the code of interest for workspace auto-discovery. " +
        "WARNING: The first call loads an MSBuildWorkspace — expect 10–30s on large solutions. " +
        "Subsequent calls use the cached workspace. The 'workspaceLoadMs' field in the response " +
        "indicates a cold-start load time.")]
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
