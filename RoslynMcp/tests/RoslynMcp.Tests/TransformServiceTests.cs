using System.IO;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Transform;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class TransformServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TransformService _service;

    public TransformServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-transform-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _service = new TransformService(new WorkspaceManager());
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private string WriteCsFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ─── PatternTemplate unit tests ───────────────────────────────────────────

    [Fact]
    public void PatternTemplate_Parse_Expression_Succeeds()
    {
        var t = PatternTemplate.Parse("{obj}.GetById({id})", "{obj}.FindByIdAsync({id})");
        Assert.False(t.IsStatement);
        Assert.IsAssignableFrom<Microsoft.CodeAnalysis.SyntaxNode>(t.FromNode);
    }

    [Fact]
    public void PatternTemplate_Parse_Statement_Succeeds()
    {
        var t = PatternTemplate.Parse("return {x};", "return await {x};");
        Assert.True(t.IsStatement);
    }

    [Fact]
    public void PatternTemplate_Parse_InvalidFrom_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            PatternTemplate.Parse("{{not valid c# >>>", "{x}"));
        Assert.Contains("could not be parsed", ex.Message);
    }

    [Fact]
    public void PatternTemplate_Parse_InvalidTo_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            PatternTemplate.Parse("{obj}.Foo()", "{{not valid c# >>>"));
        Assert.Contains("could not be parsed", ex.Message);
    }

    [Fact]
    public void PatternTemplate_Encode_ReplacesPlaceholders()
    {
        var encoded = PatternTemplate.Encode("{obj}.GetById({id})");
        Assert.Contains("__RMcp_obj__", encoded);
        Assert.Contains("__RMcp_id__", encoded);
        Assert.DoesNotContain("{obj}", encoded);
    }

    // ─── PatternMatcher unit tests ────────────────────────────────────────────

    [Fact]
    public void PatternMatcher_Match_SinglePlaceholder_Binds()
    {
        var pattern = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{x}"));
        var target = SyntaxFactory.ParseExpression("someValue");

        var bindings = PatternMatcher.Match(pattern, target);

        Assert.NotNull(bindings);
        Assert.True(bindings!.ContainsKey("x"));
        Assert.Equal("someValue", bindings["x"].ToString());
    }

    [Fact]
    public void PatternMatcher_Match_MethodCall_BindsArgument()
    {
        var pattern = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{obj}.GetById({id})"));
        var target = SyntaxFactory.ParseExpression("_repo.GetById(userId)");

        var bindings = PatternMatcher.Match(pattern, target);

        Assert.NotNull(bindings);
        Assert.Equal("_repo", bindings!["obj"].ToString());
        Assert.Equal("userId", bindings["id"].ToString());
    }

    [Fact]
    public void PatternMatcher_Match_DifferentMethodName_ReturnsNull()
    {
        var pattern = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{obj}.GetById({id})"));
        var target = SyntaxFactory.ParseExpression("_repo.GetAll()");

        var bindings = PatternMatcher.Match(pattern, target);

        Assert.Null(bindings);
    }

    [Fact]
    public void PatternMatcher_Match_DifferentArgCount_ReturnsNull()
    {
        var pattern = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{obj}.Foo({a})"));
        var target = SyntaxFactory.ParseExpression("x.Foo(a, b)");

        var bindings = PatternMatcher.Match(pattern, target);

        Assert.Null(bindings);
    }

    [Fact]
    public void PatternMatcher_Match_LiteralArgument_Binds()
    {
        var pattern = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{obj}.GetById({id})"));
        var target = SyntaxFactory.ParseExpression("repo.GetById(42)");

        var bindings = PatternMatcher.Match(pattern, target);

        Assert.NotNull(bindings);
        Assert.Equal("42", bindings!["id"].ToString());
    }

    [Fact]
    public void PatternMatcher_Match_SamePlaceholderTwice_RequiresEquivalent()
    {
        // Pattern: {a} == {a} — both must match the same value
        var pattern = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{a} == {a}"));
        var same = SyntaxFactory.ParseExpression("x == x");
        var different = SyntaxFactory.ParseExpression("x == y");

        Assert.NotNull(PatternMatcher.Match(pattern, same));
        Assert.Null(PatternMatcher.Match(pattern, different));
    }

    // ─── PatternSubstitutor unit tests ────────────────────────────────────────

    [Fact]
    public void PatternSubstitutor_Substitute_ReplacesPlaceholders()
    {
        var template = SyntaxFactory.ParseExpression(PatternTemplate.Encode("{obj}.FindByIdAsync({id})"));
        var bindings = new Dictionary<string, Microsoft.CodeAnalysis.SyntaxNode>
        {
            ["obj"] = SyntaxFactory.ParseExpression("_repo"),
            ["id"] = SyntaxFactory.ParseExpression("userId"),
        };

        var result = PatternSubstitutor.Substitute(template, bindings);

        Assert.Contains("_repo", result.ToString());
        Assert.Contains("FindByIdAsync", result.ToString());
        Assert.Contains("userId", result.ToString());
    }

    // ─── TransformService integration tests ───────────────────────────────────

    [Fact]
    public async Task Transform_SimpleMethodCall_FindsMatches()
    {
        var file = WriteCsFile("Svc.cs", """
            namespace Test;
            public class C
            {
                public void M(IRepo repo)
                {
                    repo.GetById(1);
                    repo.GetById(2);
                }
            }
            """);

        var result = await _service.TransformAsync(
            file, "{obj}.GetById({id})", "{obj}.FindByIdAsync({id})", dryRun: true);

        Assert.Null(result.Error);
        Assert.Equal(2, result.TotalMatches);
        Assert.All(result.Matches, m =>
        {
            Assert.Contains("GetById", m.Original);
            Assert.Contains("FindByIdAsync", m.Replacement);
        });
    }

    [Fact]
    public async Task Transform_DryRun_DoesNotModifyFile()
    {
        const string original = """
            namespace Test;
            public class C { public void M() { Foo.Bar(1); } }
            """;
        var file = WriteCsFile("Dry.cs", original);

        var result = await _service.TransformAsync(
            file, "{obj}.Bar({x})", "{obj}.Baz({x})", dryRun: true);

        Assert.Null(result.Error);
        Assert.Equal(1, result.TotalMatches);
        Assert.Equal(original, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Transform_Apply_ModifiesFile()
    {
        var file = WriteCsFile("Apply.cs", """
            namespace Test;
            public class C { public void M() { Foo.OldMethod(x); } }
            """);

        var result = await _service.TransformAsync(
            file, "{obj}.OldMethod({arg})", "{obj}.NewMethod({arg})");

        Assert.Null(result.Error);
        Assert.Equal(1, result.TotalMatches);
        var written = await File.ReadAllTextAsync(file);
        Assert.Contains("NewMethod", written);
        Assert.DoesNotContain("OldMethod", written);
    }

    [Fact]
    public async Task Transform_NoMatches_ReturnsEmptyAndDoesNotModifyFile()
    {
        const string original = "namespace Test; public class C { }";
        var file = WriteCsFile("Empty.cs", original);

        var result = await _service.TransformAsync(file, "{obj}.GetById({id})", "{obj}.Foo({id})");

        Assert.Null(result.Error);
        Assert.Equal(0, result.TotalMatches);
        Assert.Equal(original, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Transform_InvalidFromPattern_ReturnsError()
    {
        var file = WriteCsFile("X.cs", "namespace Test; public class C { }");

        var result = await _service.TransformAsync(file, "{{not valid c#>>>", "{x}");

        Assert.NotNull(result.Error);
        Assert.Contains("could not be parsed", result.Error);
    }

    [Fact]
    public async Task Transform_GlobPattern_MatchesMultipleFiles()
    {
        WriteCsFile("A.cs", "namespace Test; public class A { void M() { Repo.GetById(1); } }");
        WriteCsFile("B.cs", "namespace Test; public class B { void M() { Repo.GetById(2); } }");

        var glob = Path.Combine(_tempDir, "*.cs");
        var result = await _service.TransformAsync(
            glob, "{obj}.GetById({id})", "{obj}.FindByIdAsync({id})", dryRun: true);

        Assert.Null(result.Error);
        Assert.Equal(2, result.TotalMatches);
        Assert.Equal(2, result.FilesAffected);
    }

    [Fact]
    public async Task Transform_NonNestedMatches_OuterMatchWins()
    {
        // Outer: Foo.GetById(Bar.GetById(x))
        // Pattern matches at outer level → inner should NOT also be replaced
        var file = WriteCsFile("Nested.cs", """
            namespace Test;
            public class C { void M() { var x = Foo.GetById(Bar.GetById(id)); } }
            """);

        var result = await _service.TransformAsync(
            file, "{obj}.GetById({arg})", "{obj}.FindById({arg})", dryRun: true);

        // The outer match captures Bar.GetById(id) as the {arg} binding.
        // Only ONE match at the outermost level (non-nested).
        Assert.Equal(1, result.TotalMatches);
        Assert.Contains("Foo.FindById", result.Matches[0].Replacement);
    }

    [Fact]
    public async Task Transform_ExpressionInReturnStatement_IsFound()
    {
        var file = WriteCsFile("Return.cs", """
            namespace Test;
            public class C
            {
                public object M(IRepo repo) => repo.GetById(1);
                public object N(IRepo repo) { return repo.GetById(2); }
            }
            """);

        var result = await _service.TransformAsync(
            file, "{obj}.GetById({id})", "{obj}.FindByIdAsync({id})", dryRun: true);

        Assert.Equal(2, result.TotalMatches);
    }

    [Fact]
    public async Task Transform_Pagination_ReturnsCorrectPage()
    {
        // Create a file with 5 matches
        var file = WriteCsFile("Many.cs", """
            namespace Test;
            public class C
            {
                void M() { F(1); F(2); F(3); F(4); F(5); }
                int F(int x) => x;
            }
            """);

        var page1 = await _service.TransformAsync(file, "F({x})", "G({x})", dryRun: true, maxResults: 2, offset: 0);
        var page2 = await _service.TransformAsync(file, "F({x})", "G({x})", dryRun: true, maxResults: 2, offset: 2);
        var page3 = await _service.TransformAsync(file, "F({x})", "G({x})", dryRun: true, maxResults: 2, offset: 4);

        Assert.Equal(5, page1.TotalMatches);
        Assert.Equal(2, page1.Returned);
        Assert.True(page1.HasMore);

        Assert.Equal(5, page2.TotalMatches);
        Assert.Equal(2, page2.Returned);

        Assert.Equal(5, page3.TotalMatches);
        Assert.Equal(1, page3.Returned);
        Assert.False(page3.HasMore);
    }

    [Fact]
    public async Task Transform_MatchReportsLineNumber()
    {
        var file = WriteCsFile("Lines.cs", """
            namespace Test;
            public class C
            {
                void M(IRepo r) { r.GetById(1); }
            }
            """);

        var result = await _service.TransformAsync(
            file, "{obj}.GetById({id})", "{obj}.FindByIdAsync({id})", dryRun: true);

        Assert.Single(result.Matches);
        Assert.True(result.Matches[0].Line > 0);
    }

    [Fact]
    public async Task Transform_Apply_PreservesIndentation()
    {
        var file = WriteCsFile("Indent.cs", """
            namespace Test;
            public class C
            {
                void M(IRepo r)
                {
                    r.GetById(1);
                }
            }
            """);

        await _service.TransformAsync(file, "{obj}.GetById({id})", "{obj}.FindByIdAsync({id})");

        var content = await File.ReadAllTextAsync(file);
        // The replaced line should still have its original indentation
        Assert.Contains("    r.FindByIdAsync(1)", content);
    }

    [Fact]
    public async Task Transform_StatementPattern_Matches()
    {
        var file = WriteCsFile("Stmt.cs", """
            namespace Test;
            public class C
            {
                object M() { return null; }
            }
            """);

        var result = await _service.TransformAsync(
            file, "return {x};", "return {x} ?? throw new InvalidOperationException();", dryRun: true);

        Assert.Null(result.Error);
        Assert.Equal(1, result.TotalMatches);
        Assert.Contains("throw new InvalidOperationException()", result.Matches[0].Replacement);
    }

    [Fact]
    public async Task Transform_NoArgMethod_Matches()
    {
        var file = WriteCsFile("NoArg.cs", """
            namespace Test;
            public class C { void M(ISvc svc) { svc.Refresh(); } }
            """);

        var result = await _service.TransformAsync(
            file, "{obj}.Refresh()", "{obj}.RefreshAsync()", dryRun: true);

        Assert.Equal(1, result.TotalMatches);
        Assert.Contains("RefreshAsync()", result.Matches[0].Replacement);
    }
}
