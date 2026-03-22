using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using RoslynMcp.Core.Analysis;

namespace RoslynMcp.Server.Tools;

[McpServerToolType]
public sealed class FindTool(PatternFinder patternFinder)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    [McpServerTool(Name = "find")]
    [Description(
        "Find all occurrences of a syntax pattern in one or more C# files. " +
        "The 'file' parameter accepts an exact path, a glob (e.g. 'src/**/*.cs'), or a semicolon-separated list. " +
        "Exactly one of 'methodCall' or 'syntaxKind' must be provided. " +
        "'methodCall' finds all invocations of a method by simple name (e.g. 'GetById'). " +
        "'syntaxKind' finds all AST nodes of a given kind (e.g. 'LocalDeclarationStatement', 'IfStatement'). " +
        "For structural pattern matching with {placeholder} wildcards, use the 'transform' tool with dryRun=true. " +
        "Results are paginated via maxResults and offset. totalMatches always reflects the full count.")]
    public async Task<string> FindAsync(
        [Description("Path to a .cs file, a glob like 'src/**/*.cs', or semicolon-separated list.")] string file,
        [Description("Find all call sites of a method by simple name, e.g. 'GetById'.")] string? methodCall = null,
        [Description("Find all AST nodes of a given SyntaxKind, e.g. 'LocalDeclarationStatement', 'InvocationExpression'.")] string? syntaxKind = null,
        [Description("Not used — for structural pattern matching use the 'transform' tool with dryRun=true.")] string? pattern = null,
        [Description("Maximum number of results per page (default 20).")] int maxResults = 20,
        [Description("Number of results to skip (default 0).")] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (pattern is not null)
                return JsonSerializer.Serialize(new
                {
                    error = "The 'pattern' parameter is not supported here. " +
                            "Use the 'transform' tool with dryRun=true for structural pattern matching with {placeholder} wildcards."
                }, JsonOptions);

            if (methodCall is not null)
            {
                var result = await patternFinder.FindByMethodCallAsync(
                    file, methodCall, maxResults, offset, cancellationToken);
                return JsonSerializer.Serialize(result, JsonOptions);
            }

            if (syntaxKind is not null)
            {
                var result = await patternFinder.FindBySyntaxKindAsync(
                    file, syntaxKind, maxResults, offset, cancellationToken);
                return JsonSerializer.Serialize(result, JsonOptions);
            }

            return JsonSerializer.Serialize(new
            {
                error = "Provide exactly one of: methodCall, syntaxKind, or pattern."
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }
    }
}
