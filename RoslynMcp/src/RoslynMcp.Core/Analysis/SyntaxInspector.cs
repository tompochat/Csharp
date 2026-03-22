using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class SyntaxInspector(WorkspaceManager workspaceManager)
{
    private const int DefaultDepth = 2;
    private const int FullTreeDepth = 5;
    private const int MaxTextLength = 200;

    /// <summary>
    /// Returns syntax tree information for the node(s) at the given 1-based line number.
    /// When <paramref name="showTypes"/> is true, attempts type resolution via a single-file
    /// compilation (partial — cross-project types may not resolve).
    /// </summary>
    public async Task<InspectResult> InspectLineAsync(
        string filePath,
        int line,
        bool showTypes = false,
        bool fullTree = false,
        CancellationToken ct = default)
    {
        var fullPath = WorkspaceDiscovery.ValidateCsFile(filePath);

        SyntaxTree tree;
        Microsoft.CodeAnalysis.SemanticModel? semanticModel = null;

        if (showTypes)
        {
            var (t, compilation) = await workspaceManager.GetSingleFileCompilationAsync(fullPath, ct);
            tree = t;
            semanticModel = compilation.GetSemanticModel(t);
        }
        else
        {
            tree = await workspaceManager.GetSyntaxTreeAsync(fullPath, ct);
        }

        var root = await tree.GetRootAsync(ct);
        var text = await tree.GetTextAsync(ct);
        var lines = text.Lines;

        if (line < 1 || line > lines.Count)
            throw new ArgumentOutOfRangeException(nameof(line),
                $"Line {line} is out of range (file has {lines.Count} lines).");

        var lineSpan = lines[line - 1].Span;

        // Find the most-specific (smallest) node whose span contains the line start.
        var targetNode = root.FindNode(lineSpan, getInnermostNodeForTie: true);

        // Walk up to a statement or declaration boundary for a more useful result.
        targetNode = FindMeaningfulAncestor(targetNode);

        var depth = fullTree ? FullTreeDepth : DefaultDepth;
        var nodeInfo = DumpNode(targetNode, depth);

        Models.ResolvedTypeInfo? typeInfo = null;
        if (showTypes && semanticModel is not null)
            typeInfo = ResolveTypeInfo(targetNode, semanticModel);

        return new InspectResult(
            File: fullPath,
            Line: line,
            NodeKind: targetNode.Kind().ToString(),
            NodeText: TokenOptimizer.Truncate(
                TokenOptimizer.StripIndentation(targetNode.ToString()), MaxTextLength),
            Children: nodeInfo.Children ?? [],
            ResolvedType: typeInfo);
    }

    private static SyntaxNode FindMeaningfulAncestor(SyntaxNode node)
    {
        // Walk up until we hit a statement, member declaration, or type declaration.
        var current = node;
        while (current.Parent is not null)
        {
            if (current is Microsoft.CodeAnalysis.CSharp.Syntax.StatementSyntax
                or Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax
                or Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)
                return current;
            current = current.Parent;
        }
        return node;
    }

    private static SyntaxNodeInfo DumpNode(SyntaxNode node, int depth)
    {
        var text = TokenOptimizer.Truncate(
            TokenOptimizer.StripIndentation(node.ToString()), MaxTextLength);

        if (depth <= 0)
            return new SyntaxNodeInfo(node.Kind().ToString(), text);

        var childNodes = node.ChildNodesAndTokens()
            .Where(c => c.IsNode)
            .Select(c => DumpNode(c.AsNode()!, depth - 1))
            .ToList();

        return new SyntaxNodeInfo(
            Kind: node.Kind().ToString(),
            Text: text,
            Children: childNodes.Count > 0 ? childNodes : null);
    }

    private static Models.ResolvedTypeInfo ResolveTypeInfo(SyntaxNode node, Microsoft.CodeAnalysis.SemanticModel model)
    {
        // Try to get type info for expression nodes.
        if (node is Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax expr)
        {
            var typeInfo = model.GetTypeInfo(expr);
            if (typeInfo.Type is not null)
                return new Models.ResolvedTypeInfo(
                    TypeName: typeInfo.Type.ToDisplayString(),
                    Symbol: null);
        }

        // Try symbol info for declarations and identifiers.
        var symbolInfo = model.GetSymbolInfo(node);
        if (symbolInfo.Symbol is not null)
            return new Models.ResolvedTypeInfo(
                TypeName: null,
                Symbol: symbolInfo.Symbol.ToDisplayString());

        // Try declared symbol (for method/class/field declarations).
        var declaredSymbol = model.GetDeclaredSymbol(node);
        if (declaredSymbol is not null)
            return new Models.ResolvedTypeInfo(
                TypeName: null,
                Symbol: declaredSymbol.ToDisplayString());

        return new Models.ResolvedTypeInfo(
            TypeName: null,
            Symbol: null,
            Warning: "Type resolution unavailable for this node kind. " +
                     "Full type info requires project context (Phase 2).");
    }
}
