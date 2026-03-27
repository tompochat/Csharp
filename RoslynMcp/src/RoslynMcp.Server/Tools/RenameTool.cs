using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class RenameTool(RenameService renameService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "rename")]
    [Description(
        "Renames a C# symbol across the entire solution using Roslyn semantic analysis. " +
        "Finds all usages including cross-project references. " +
        "Use dryRun=true to preview. Provide a .cs file for workspace discovery.")]
    public async Task<string> RenameAsync(
        [Description("Partial or full symbol name, e.g. 'GetById', 'UserService.GetById'.")] string symbol,
        [Description("The new name for the symbol.")] string newName,
        [Description("A .cs file near the code — used to auto-discover the project/solution.")] string? file = null,
        [Description("If true, preview changes without writing files. Default: false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await renameService.RenameAsync(
                symbol, newName, file, dryRun, cancellationToken);
            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
