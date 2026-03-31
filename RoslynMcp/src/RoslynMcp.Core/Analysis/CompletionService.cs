using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class CompletionService(IWorkspaceManager workspaceManager)
{
    private static readonly SymbolDisplayFormat SignatureFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions:
            SymbolDisplayMemberOptions.IncludeType |
            SymbolDisplayMemberOptions.IncludeParameters |
            SymbolDisplayMemberOptions.IncludeAccessibility |
            SymbolDisplayMemberOptions.IncludeModifiers,
        parameterOptions:
            SymbolDisplayParameterOptions.IncludeType |
            SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeDefaultValue,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions:
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat CompactSignatureFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions:
            SymbolDisplayMemberOptions.IncludeType |
            SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions:
            SymbolDisplayParameterOptions.IncludeType |
            SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeDefaultValue,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions:
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// Returns the members of a type resolved by name (Mode A) or by position in a file (Mode B).
    /// </summary>
    public async Task<object> GetCompletionsAsync(
        string filePath,
        string? typeName = null,
        int? line = null,
        int? column = null,
        string filter = "all",
        bool includeInherited = true,
        CancellationToken ct = default)
    {
        bool hasTypeName = !string.IsNullOrWhiteSpace(typeName);
        bool hasPosition = line.HasValue && column.HasValue;

        if (!hasTypeName && !hasPosition)
            return CompletionResult.FromError(
                "Provide either 'typeName' for type lookup or 'line'+'column' for position-based resolution.");

        if (hasTypeName && hasPosition)
            return CompletionResult.FromError(
                "Provide either 'typeName' or 'line'+'column', not both.");

        var projectOrSln = WorkspaceDiscovery.FindNearestProjectOrSolution(filePath);
        if (projectOrSln is null)
            return CompletionResult.FromError(
                "Could not find a .csproj or .sln file. Provide a 'file' inside a C# project.");

        Solution solution;
        long loadMs;
        try
        {
            (solution, loadMs) = await workspaceManager.GetOrLoadSolutionAsync(projectOrSln, ct);
        }
        catch (WorkspaceLoadException ex)
        {
            return CompletionResult.FromError(
                ex.Message,
                errorCode: ex.ErrorCode,
                innerError: ex.InnerError,
                exceptionDetail: ex.ExceptionDetail,
                workspaceDiagnostics: ex.WorkspaceDiagnostics,
                msbuildPath: ex.MsBuildPath,
                msbuildSource: ex.MsBuildSource,
                msbuildVersion: ex.MsBuildVersion,
                hint: ex.GetGuidance(),
                serverVersion: ServerRuntimeInfo.ServerVersion,
                serverProcessId: ServerRuntimeInfo.ProcessId,
                serverStartedAtUtc: ServerRuntimeInfo.StartedAtUtc);
        }

        ITypeSymbol? typeSymbol;
        if (hasTypeName)
        {
            var resolved = await ResolveTypeByNameAsync(typeName!, solution, ct);
            if (resolved is CompletionCandidatesResult ambiguous)
                return ambiguous;
            if (resolved is CompletionResult errorResult)
                return errorResult;
            typeSymbol = (ITypeSymbol)resolved!;
        }
        else
        {
            var resolved = await ResolveTypeByPositionAsync(filePath, line!.Value, column!.Value, solution, ct);
            if (resolved is CompletionResult errorResult)
                return errorResult;
            typeSymbol = (ITypeSymbol)resolved!;
        }

        var members = CollectMembers(typeSymbol, filter, includeInherited);
        var baseTypes = GetBaseTypeNames(typeSymbol);

        return new CompletionResult(
            ResolvedType: typeSymbol.ToDisplayString(),
            BaseTypes: baseTypes,
            Members: members,
            TotalMembers: members.Methods.Count + members.Properties.Count +
                          members.Fields.Count + members.Events.Count,
            WorkspaceLoadMs: loadMs > 0 ? loadMs : null,
            ServerVersion: ServerRuntimeInfo.ServerVersion,
            ServerProcessId: ServerRuntimeInfo.ProcessId,
            ServerStartedAtUtc: ServerRuntimeInfo.StartedAtUtc);
    }

    private static async Task<object> ResolveTypeByNameAsync(
        string typeName, Solution solution, CancellationToken ct)
    {
        var simpleName = typeName.Contains('.')
            ? typeName[(typeName.LastIndexOf('.') + 1)..]
            : typeName;

        var allMatches = new List<INamedTypeSymbol>();

        foreach (var project in solution.Projects)
        {
            ct.ThrowIfCancellationRequested();
            var compilation = await project.GetCompilationAsync(ct);
            if (compilation is null) continue;

            var exact = compilation.GetTypeByMetadataName(typeName);
            if (exact is not null)
                return exact;

            var candidates = compilation.GetSymbolsWithName(
                    name => name.Equals(simpleName, StringComparison.OrdinalIgnoreCase),
                    SymbolFilter.Type, ct)
                .OfType<INamedTypeSymbol>()
                .ToList();

            allMatches.AddRange(candidates);
        }

        var deduped = allMatches
            .GroupBy(s => s.ToDisplayString())
            .Select(g => g.First())
            .ToList();

        if (deduped.Count == 0)
            return CompletionResult.FromError(
                $"No type named '{typeName}' found in the solution or its references.");

        if (deduped.Count == 1)
            return deduped[0];

        var normalised = typeName.Replace(" ", "");
        var filtered = deduped
            .Where(s => s.ToDisplayString().Contains(normalised, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (filtered.Count == 1)
            return filtered[0];

        var candidates2 = (filtered.Count > 0 ? filtered : deduped)
            .Select(s => new SymbolCandidate(s.ToDisplayString(), s.Kind.ToString()))
            .ToList();
        return new CompletionCandidatesResult(typeName, candidates2);
    }

    private static async Task<object> ResolveTypeByPositionAsync(
        string filePath, int line, int column, Solution solution, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(filePath);
        Document? document = null;
        foreach (var docId in solution.GetDocumentIdsWithFilePath(fullPath))
        {
            document = solution.GetDocument(docId);
            if (document is not null) break;
        }

        if (document is null)
            return CompletionResult.FromError(
                $"File '{fullPath}' not found in the loaded solution. Ensure it belongs to a project in the solution.");

        var semanticModel = await document.GetSemanticModelAsync(ct);
        if (semanticModel is null)
            return CompletionResult.FromError("Could not obtain semantic model for the document.");

        var root = await document.GetSyntaxRootAsync(ct);
        if (root is null)
            return CompletionResult.FromError("Could not parse the document.");

        var text = await document.GetTextAsync(ct);
        if (line < 1 || line > text.Lines.Count)
            return CompletionResult.FromError(
                $"Line {line} is out of range (file has {text.Lines.Count} lines).");

        var lineInfo = text.Lines[line - 1];
        var col0 = Math.Max(0, Math.Min(column - 1, lineInfo.End - lineInfo.Start));
        var position = lineInfo.Start + col0;

        var token = root.FindToken(position);
        var node = token.Parent;

        while (node is not null)
        {
            var typeInfo = semanticModel.GetTypeInfo(node, ct);
            if (typeInfo.Type is not null && typeInfo.Type.TypeKind != TypeKind.Error)
                return typeInfo.Type;

            var symbolInfo = semanticModel.GetSymbolInfo(node, ct);
            if (symbolInfo.Symbol is ILocalSymbol local && local.Type.TypeKind != TypeKind.Error)
                return local.Type;
            if (symbolInfo.Symbol is IParameterSymbol param && param.Type.TypeKind != TypeKind.Error)
                return param.Type;
            if (symbolInfo.Symbol is IFieldSymbol field && field.Type.TypeKind != TypeKind.Error)
                return field.Type;
            if (symbolInfo.Symbol is IPropertySymbol prop && prop.Type.TypeKind != TypeKind.Error)
                return prop.Type;
            if (symbolInfo.Symbol is INamedTypeSymbol namedType)
                return namedType;

            if (node is VariableDeclaratorSyntax declarator)
            {
                var declaredSym = semanticModel.GetDeclaredSymbol(declarator, ct);
                if (declaredSym is ILocalSymbol declLocal && declLocal.Type.TypeKind != TypeKind.Error)
                    return declLocal.Type;
            }

            node = node.Parent;
        }

        return CompletionResult.FromError(
            $"Could not resolve a type at line {line}, column {column}.");
    }

    private static CompletionMembers CollectMembers(
        ITypeSymbol type, string filter, bool includeInherited)
    {
        var allMembers = new List<ISymbol>();

        if (includeInherited)
        {
            var current = type;
            var seen = new HashSet<string>();
            while (current is not null)
            {
                foreach (var m in current.GetMembers())
                {
                    var sig = m.ToDisplayString(CompactSignatureFormat);
                    if (seen.Add(sig))
                        allMembers.Add(m);
                }
                current = current.BaseType;
            }

            foreach (var iface in type.AllInterfaces)
                foreach (var m in iface.GetMembers())
                {
                    var sig = m.ToDisplayString(CompactSignatureFormat);
                    if (seen.Add(sig))
                        allMembers.Add(m);
                }
        }
        else
        {
            allMembers.AddRange(type.GetMembers());
        }

        var accessible = allMembers
            .Where(m => !m.IsImplicitlyDeclared)
            .Where(m => m.DeclaredAccessibility is
                Accessibility.Public or
                Accessibility.Protected or
                Accessibility.ProtectedOrInternal)
            .ToList();

        var methods = new List<string>();
        var properties = new List<string>();
        var fields = new List<string>();
        var events = new List<string>();

        foreach (var member in accessible)
        {
            var sig = member.ToDisplayString(CompactSignatureFormat);
            switch (member)
            {
                case IMethodSymbol ms when ms.MethodKind == MethodKind.Ordinary:
                    if (filter is "all" or "methods") methods.Add(sig);
                    break;
                case IPropertySymbol:
                    if (filter is "all" or "properties") properties.Add(sig);
                    break;
                case IFieldSymbol fs when !fs.IsImplicitlyDeclared:
                    if (filter is "all" or "fields") fields.Add(sig);
                    break;
                case IEventSymbol:
                    if (filter is "all" or "events") events.Add(sig);
                    break;
            }
        }

        return new CompletionMembers(methods, properties, fields, events);
    }

    private static IReadOnlyList<string> GetBaseTypeNames(ITypeSymbol type)
    {
        var result = new List<string>();
        var current = type.BaseType;
        while (current is not null && current.SpecialType != SpecialType.System_Object)
        {
            result.Add(current.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
            current = current.BaseType;
        }
        foreach (var iface in type.AllInterfaces)
            result.Add(iface.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        return result;
    }
}
