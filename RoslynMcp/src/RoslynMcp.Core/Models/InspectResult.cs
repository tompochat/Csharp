namespace RoslynMcp.Core.Models;

public sealed record InspectResult(
    string File,
    int Line,
    string NodeKind,
    string NodeText,
    IReadOnlyList<SyntaxNodeInfo> Children,
    ResolvedTypeInfo? ResolvedType = null,
    string? Warning = null);

public sealed record SyntaxNodeInfo(
    string Kind,
    string Text,
    IReadOnlyList<SyntaxNodeInfo>? Children = null);

public sealed record ResolvedTypeInfo(
    string? TypeName,
    string? Symbol,
    string? Warning = null);
