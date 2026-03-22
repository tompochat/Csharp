using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class ReferenceFinder(WorkspaceManager workspaceManager, FqnFuzzyMatcher fuzzyMatcher)
{
    /// <summary>
    /// Finds all references (or callers, implementations, overrides, or derived types)
    /// of the given symbol across the solution discovered from <paramref name="hintFile"/>.
    /// </summary>
    public async Task<object> FindReferencesAsync(
        string symbolName,
        string kind = "references",
        string scope = "solution",
        string? hintFile = null,
        int maxResults = 20,
        int offset = 0,
        CancellationToken ct = default)
    {
        // Discover the project/solution from the hint file or cwd
        var searchRoot = hintFile is not null
            ? WorkspaceDiscovery.FindNearestProjectOrSolution(hintFile)
            : WorkspaceDiscovery.FindNearestProjectOrSolution(System.IO.Directory.GetCurrentDirectory() + "/_.cs");

        if (searchRoot is null)
            return new { error = "Could not find a .csproj or .sln file. Provide a 'file' parameter near the code you want to search." };

        var (solution, loadMs) = await workspaceManager.GetOrLoadSolutionAsync(searchRoot, ct);

        // Resolve the symbol via fuzzy matching
        var matchResult = await fuzzyMatcher.ResolveAsync(symbolName, solution, ct);

        if (matchResult.IsNotFound)
            return new { error = matchResult.ErrorMessage };

        if (matchResult.IsAmbiguous)
            return matchResult.Ambiguous!;

        var symbol = matchResult.Symbol!;
        var resolvedFqn = symbol.ToDisplayString();

        // Apply scope filter
        IEnumerable<Project>? scopedProjects = scope switch
        {
            "project" when hintFile is not null => GetProjectsForFile(solution, hintFile),
            "file" => null, // handled per-location below
            _ => null, // "solution" — no filter
        };

        // Collect references according to kind
        var rawItems = await CollectReferenceItemsAsync(symbol, kind, solution, scopedProjects, ct);

        // Apply file-scope filter if requested
        if (scope == "file" && hintFile is not null)
        {
            var fullHint = System.IO.Path.GetFullPath(hintFile);
            rawItems = rawItems.Where(r => r.File.Equals(fullHint, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var total = rawItems.Count;
        var page = rawItems.Skip(offset).Take(maxResults).ToList();

        return new FindReferencesResult(
            ResolvedFqn: resolvedFqn,
            Kind: kind,
            TotalReferences: total,
            Returned: page.Count,
            Offset: offset,
            HasMore: offset + page.Count < total,
            References: page,
            WorkspaceLoadMs: loadMs > 0 ? loadMs : null);
    }

    private static IEnumerable<Project> GetProjectsForFile(Solution solution, string filePath)
    {
        var full = System.IO.Path.GetFullPath(filePath);
        return solution.Projects.Where(p =>
            p.Documents.Any(d => d.FilePath?.Equals(full, StringComparison.OrdinalIgnoreCase) == true));
    }

    private async Task<List<ReferenceItem>> CollectReferenceItemsAsync(
        ISymbol symbol,
        string kind,
        Solution solution,
        IEnumerable<Project>? scopedProjects,
        CancellationToken ct)
    {
        var scopedSolution = scopedProjects is null
            ? solution
            : solution; // SymbolFinder APIs take Solution; we filter results afterward by project docs

        var items = new List<ReferenceItem>();

        switch (kind.ToLowerInvariant())
        {
            case "references":
            {
                var refs = await SymbolFinder.FindReferencesAsync(symbol, scopedSolution, ct);
                foreach (var symRef in refs)
                    foreach (var loc in symRef.Locations)
                    {
                        if (scopedProjects is not null && !IsInProjects(loc.Document, scopedProjects))
                            continue;
                        items.Add(await ToReferenceItemAsync(loc.Document, loc.Location, ct));
                    }
                break;
            }

            case "callers":
            {
                var callers = await SymbolFinder.FindCallersAsync(symbol, scopedSolution, ct);
                foreach (var caller in callers)
                    foreach (var loc in caller.Locations)
                    {
                        var doc = GetDocument(solution, loc);
                        if (doc is null) continue;
                        if (scopedProjects is not null && !IsInProjects(doc, scopedProjects))
                            continue;
                        items.Add(await ToReferenceItemAsync(doc, loc, ct));
                    }
                break;
            }

            case "implementations":
            {
                var impls = await SymbolFinder.FindImplementationsAsync(symbol, scopedSolution, cancellationToken: ct);
                foreach (var impl in impls)
                    items.AddRange(GetDeclarationItems(impl, solution, scopedProjects));
                break;
            }

            case "overrides":
            {
                var overrides = await SymbolFinder.FindOverridesAsync(symbol, scopedSolution, cancellationToken: ct);
                foreach (var ov in overrides)
                    items.AddRange(GetDeclarationItems(ov, solution, scopedProjects));
                break;
            }

            case "derived":
            {
                if (symbol is INamedTypeSymbol namedType)
                {
                    IEnumerable<INamedTypeSymbol> derived;
                    if (namedType.TypeKind == TypeKind.Interface)
                        derived = (await SymbolFinder.FindImplementationsAsync(namedType, scopedSolution, transitive: false, cancellationToken: ct))
                            .OfType<INamedTypeSymbol>();
                    else
                        derived = await SymbolFinder.FindDerivedClassesAsync(namedType, scopedSolution, transitive: false, cancellationToken: ct);

                    foreach (var d in derived)
                        items.AddRange(GetDeclarationItems(d, solution, scopedProjects));
                }
                else
                {
                    items.Add(new ReferenceItem(
                        File: "",
                        Line: 0,
                        Context: $"'derived' kind only applies to class or interface symbols. '{symbol.ToDisplayString()}' is a {symbol.Kind}."));
                }
                break;
            }

            default:
                throw new ArgumentException(
                    $"Unknown kind '{kind}'. Valid values: references, callers, implementations, overrides, derived.");
        }

        return items;
    }

    private static List<ReferenceItem> GetDeclarationItems(
        ISymbol symbol, Solution solution, IEnumerable<Project>? scopedProjects)
    {
        var items = new List<ReferenceItem>();
        foreach (var loc in symbol.Locations)
        {
            if (!loc.IsInSource || loc.SourceTree is null) continue;
            var doc = GetDocument(solution, loc);
            if (doc is null) continue;
            if (scopedProjects is not null && !IsInProjects(doc, scopedProjects)) continue;

            var lineSpan = loc.GetLineSpan();
            var line = lineSpan.StartLinePosition.Line + 1;
            var fqn = symbol.ToDisplayString();

            items.Add(new ReferenceItem(
                File: loc.SourceTree.FilePath,
                Line: line,
                Context: TokenOptimizer.Truncate(fqn, 200)));
        }
        return items;
    }

    private static async Task<ReferenceItem> ToReferenceItemAsync(
        Document document, Location location, CancellationToken ct)
    {
        var filePath = document.FilePath ?? document.Name;
        var lineSpan = location.GetLineSpan();
        var lineNumber = lineSpan.StartLinePosition.Line + 1;

        string context;
        try
        {
            var text = await document.GetTextAsync(ct);
            var lineText = text.Lines[lineSpan.StartLinePosition.Line].ToString();
            context = TokenOptimizer.StripIndentation(lineText);
        }
        catch
        {
            context = $"(line {lineNumber})";
        }

        return new ReferenceItem(File: filePath, Line: lineNumber, Context: context);
    }

    private static Document? GetDocument(Solution solution, Location location)
    {
        if (location.SourceTree is null) return null;
        return solution.GetDocument(location.SourceTree);
    }

    private static bool IsInProjects(Document doc, IEnumerable<Project> projects) =>
        projects.Any(p => p.Id == doc.Project.Id);
}
