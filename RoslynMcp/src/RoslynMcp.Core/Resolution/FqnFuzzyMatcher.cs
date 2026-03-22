using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using RoslynMcp.Core.Models;

namespace RoslynMcp.Core.Resolution;

public sealed class FqnFuzzyMatcher
{
    /// <summary>
    /// Resolves a partial symbol name to the matching Roslyn <see cref="ISymbol"/> in the solution.
    /// <para>
    /// Supports imprecise inputs like <c>"GetById"</c>, <c>"UserService.GetById"</c>,
    /// or <c>"Services.UserService.GetById"</c>. Returns the resolved symbol if unambiguous,
    /// a list of candidates if ambiguous, or null with an error message if not found.
    /// </para>
    /// </summary>
    public async Task<FuzzyMatchResult> ResolveAsync(
        string partialName,
        Solution solution,
        CancellationToken ct = default)
    {
        // Extract the simple name (last dot-separated segment) for the initial declaration search.
        var simpleName = partialName.Contains('.')
            ? partialName[(partialName.LastIndexOf('.') + 1)..]
            : partialName;

        // Search all projects for symbols with this simple name.
        var allCandidates = new List<ISymbol>();
        foreach (var project in solution.Projects)
        {
            ct.ThrowIfCancellationRequested();
            var declarations = await SymbolFinder.FindDeclarationsAsync(
                project, simpleName, ignoreCase: true, ct);
            allCandidates.AddRange(declarations);
        }

        if (allCandidates.Count == 0)
        {
            // Nothing found by simple name — try a broader search with the full partial name
            return FuzzyMatchResult.NotFound(partialName,
                $"No symbol named '{simpleName}' found in the solution.");
        }

        // Filter to those whose FQN contains the partial name as a suffix or substring.
        // Normalise both sides to handle case differences.
        var normalised = partialName.Replace(" ", "");
        var matches = allCandidates
            .Where(s =>
            {
                var fqn = s.ToDisplayString();
                // Check suffix match: "GetById" matches "MyApp.Services.UserService.GetById(int)"
                // Check substring match: "UserService.GetById" matches anywhere in the FQN
                return fqn.Contains(normalised, StringComparison.OrdinalIgnoreCase)
                    || fqn.EndsWith(normalised, StringComparison.OrdinalIgnoreCase);
            })
            // De-duplicate by FQN
            .GroupBy(s => s.ToDisplayString())
            .Select(g => g.First())
            .ToList();

        if (matches.Count == 0)
            return FuzzyMatchResult.NotFound(partialName,
                $"Found symbols named '{simpleName}' but none matched the partial name '{partialName}'.\n" +
                $"Candidates: {string.Join(", ", allCandidates.Select(s => s.ToDisplayString()))}");

        if (matches.Count == 1)
            return FuzzyMatchResult.Resolved(matches[0]);

        // Ambiguous — return candidates for the agent to disambiguate.
        var candidates = matches
            .Select(s => new SymbolCandidate(s.ToDisplayString(), s.Kind.ToString()))
            .ToList();
        return FuzzyMatchResult.CreateAmbiguous(partialName, candidates);
    }
}

public sealed class FuzzyMatchResult
{
    public ISymbol? Symbol { get; private init; }
    public AmbiguousSymbolResult? Ambiguous { get; private init; }
    public string? ErrorMessage { get; private init; }
    public bool IsResolved => Symbol is not null;
    public bool IsAmbiguous => Ambiguous is not null;
    public bool IsNotFound => ErrorMessage is not null && Symbol is null && Ambiguous is null;

    public static FuzzyMatchResult Resolved(ISymbol symbol) =>
        new() { Symbol = symbol };

    public static FuzzyMatchResult CreateAmbiguous(string inputName, IReadOnlyList<SymbolCandidate> candidates) =>
        new() { Ambiguous = new AmbiguousSymbolResult(inputName, candidates) };

    public static FuzzyMatchResult NotFound(string inputName, string message) =>
        new() { ErrorMessage = message };
}
