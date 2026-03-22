using Microsoft.CodeAnalysis;

namespace RoslynMcp.Core.Transform;

/// <summary>
/// Structurally matches a parsed pattern node against a target AST node.
/// <para>
/// Matching rules:
/// <list type="bullet">
///   <item>A placeholder <c>IdentifierNameSyntax</c> binds to ANY node at that position.</item>
///   <item>Non-placeholder nodes must have the same <see cref="SyntaxNode.RawKind"/>.</item>
///   <item>Child counts must match exactly — argument lists of different arities do not match.</item>
///   <item>Tokens (operators, keywords, punctuation) must have equal <see cref="SyntaxToken.ValueText"/>.</item>
///   <item>If the same placeholder appears more than once, all captures must be structurally equivalent.</item>
/// </list>
/// </para>
/// </summary>
public static class PatternMatcher
{
    /// <summary>
    /// Returns a binding dictionary on structural match, or <c>null</c> on mismatch.
    /// </summary>
    public static IReadOnlyDictionary<string, SyntaxNode>? Match(SyntaxNode pattern, SyntaxNode target)
    {
        // Placeholder: bind to whatever node is at this position (any kind).
        if (PatternTemplate.IsPlaceholder(pattern, out var name))
            return new Dictionary<string, SyntaxNode>(StringComparer.Ordinal) { [name] = target };

        // Non-placeholder: kinds must match.
        if (pattern.RawKind != target.RawKind)
            return null;

        var patternItems = pattern.ChildNodesAndTokens();
        var targetItems = target.ChildNodesAndTokens();

        // Arity must match (handles different-length argument lists, etc.)
        if (patternItems.Count != targetItems.Count)
            return null;

        var bindings = new Dictionary<string, SyntaxNode>(StringComparer.Ordinal);

        for (int i = 0; i < patternItems.Count; i++)
        {
            var pi = patternItems[i];
            var ti = targetItems[i];

            if (pi.IsNode && ti.IsNode)
            {
                var sub = Match(pi.AsNode()!, ti.AsNode()!);
                if (sub is null) return null;
                if (!Merge(bindings, sub)) return null;
            }
            else if (pi.IsToken && ti.IsToken)
            {
                // Tokens must match by value (trivia is ignored)
                if (!string.Equals(pi.AsToken().ValueText, ti.AsToken().ValueText, StringComparison.Ordinal))
                    return null;
            }
            else
            {
                // Structural mismatch: one child is a node and the other is a token
                return null;
            }
        }

        return bindings;
    }

    private static bool Merge(
        Dictionary<string, SyntaxNode> into,
        IReadOnlyDictionary<string, SyntaxNode> from)
    {
        foreach (var (key, value) in from)
        {
            if (into.TryGetValue(key, out var existing))
            {
                // Same placeholder captured twice — both must be structurally equivalent
                if (!existing.IsEquivalentTo(value, topLevel: false))
                    return false;
            }
            else
            {
                into[key] = value;
            }
        }
        return true;
    }
}
