using Microsoft.CodeAnalysis;

namespace RoslynMcp.Core.Transform;

/// <summary>
/// Replaces every <c>{placeholder}</c> node in the <c>to</c> template with its captured binding.
/// </summary>
public static class PatternSubstitutor
{
    /// <summary>
    /// Returns a new syntax node with all placeholders in <paramref name="template"/> replaced
    /// by their corresponding entries in <paramref name="bindings"/>.
    /// Trivia is stripped from captured nodes so the surrounding template trivia governs spacing.
    /// </summary>
    public static SyntaxNode Substitute(
        SyntaxNode template,
        IReadOnlyDictionary<string, SyntaxNode> bindings)
    {
        var placeholders = template
            .DescendantNodesAndSelf()
            .Where(n => PatternTemplate.IsPlaceholder(n, out _))
            .ToList();

        if (placeholders.Count == 0)
            return template;

        return template.ReplaceNodes(
            placeholders,
            (original, _) =>
            {
                PatternTemplate.IsPlaceholder(original, out var name);
                return bindings.TryGetValue(name, out var replacement)
                    ? replacement.WithoutTrivia()
                    : original;
            });
    }
}
