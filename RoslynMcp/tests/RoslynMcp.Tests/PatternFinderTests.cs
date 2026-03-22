using System.IO;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class PatternFinderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PatternFinder _finder;

    public PatternFinderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-find-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _finder = new PatternFinder(new WorkspaceManager());
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private string WriteCsFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ─── FindByMethodCall ─────────────────────────────────────────────────────

    [Fact]
    public async Task FindByMethodCall_FindsMemberAccessInvocation()
    {
        var file = WriteCsFile("Service.cs", """
            namespace Test;
            public class UserService
            {
                private readonly IRepo _repo;
                public User GetUser(int id) => _repo.GetById(id);
                public User GetAdmin(int id) => _repo.GetById(id);
            }
            """);

        var result = await _finder.FindByMethodCallAsync(file, "GetById");

        Assert.Equal(2, result.TotalMatches);
        Assert.All(result.Matches, m => Assert.Contains("GetById", m.Code));
    }

    [Fact]
    public async Task FindByMethodCall_FindsSimpleInvocation()
    {
        var file = WriteCsFile("App.cs", """
            namespace Test;
            public class App
            {
                public void Run()
                {
                    DoWork();
                    DoWork();
                    DoWork();
                }
                private void DoWork() { }
            }
            """);

        var result = await _finder.FindByMethodCallAsync(file, "DoWork");

        Assert.Equal(3, result.TotalMatches);
    }

    [Fact]
    public async Task FindByMethodCall_NoMatches_ReturnsEmptyResult()
    {
        var file = WriteCsFile("Empty.cs", """
            namespace Test;
            public class Empty { }
            """);

        var result = await _finder.FindByMethodCallAsync(file, "NonExistentMethod");

        Assert.Equal(0, result.TotalMatches);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public async Task FindByMethodCall_DoesNotMatchDifferentMethodName()
    {
        var file = WriteCsFile("Mixed.cs", """
            namespace Test;
            public class Mixed
            {
                public void M()
                {
                    _repo.GetById(1);
                    _repo.GetAll();
                }
            }
            """);

        var result = await _finder.FindByMethodCallAsync(file, "GetAll");

        Assert.Equal(1, result.TotalMatches);
        Assert.Contains("GetAll", result.Matches[0].Code);
        Assert.DoesNotContain("GetById", result.Matches[0].Code);
    }

    [Fact]
    public async Task FindByMethodCall_Pagination_ReturnsCorrectPage()
    {
        var file = WriteCsFile("Many.cs", """
            namespace Test;
            public class Many
            {
                public void M()
                {
                    F(); F(); F(); F(); F();
                }
                private void F() { }
            }
            """);

        var page1 = await _finder.FindByMethodCallAsync(file, "F", maxResults: 2, offset: 0);
        var page2 = await _finder.FindByMethodCallAsync(file, "F", maxResults: 2, offset: 2);
        var page3 = await _finder.FindByMethodCallAsync(file, "F", maxResults: 2, offset: 4);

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
    public async Task FindByMethodCall_ReturnsLineNumbers()
    {
        var file = WriteCsFile("Lines.cs", """
            namespace Test;
            public class Lines
            {
                public void M()
                {
                    _repo.GetById(1);
                }
            }
            """);

        var result = await _finder.FindByMethodCallAsync(file, "GetById");

        Assert.Single(result.Matches);
        Assert.True(result.Matches[0].Line > 0);
    }

    [Fact]
    public async Task FindByMethodCall_CodeHasLeadingIndentationStripped()
    {
        var file = WriteCsFile("Indented.cs", """
            namespace Test;
            public class Indented
            {
                public void M()
                {
                    _repo.GetById(1);
                }
            }
            """);

        var result = await _finder.FindByMethodCallAsync(file, "GetById");

        Assert.Single(result.Matches);
        // Leading whitespace should be stripped
        Assert.False(result.Matches[0].Code.StartsWith(" ") || result.Matches[0].Code.StartsWith("\t"),
            $"Code should not start with whitespace: '{result.Matches[0].Code}'");
    }

    // ─── FindBySyntaxKind ─────────────────────────────────────────────────────

    [Fact]
    public async Task FindBySyntaxKind_FindsLocalDeclarations()
    {
        var file = WriteCsFile("Locals.cs", """
            namespace Test;
            public class Locals
            {
                public void M()
                {
                    var x = 1;
                    var y = 2;
                    int z = 3;
                }
            }
            """);

        var result = await _finder.FindBySyntaxKindAsync(file, "LocalDeclarationStatement");

        Assert.Equal(3, result.TotalMatches);
    }

    [Fact]
    public async Task FindBySyntaxKind_FindsMethodDeclarations()
    {
        var file = WriteCsFile("Methods.cs", """
            namespace Test;
            public class Methods
            {
                public void A() { }
                public int B() => 1;
                private void C() { }
            }
            """);

        var result = await _finder.FindBySyntaxKindAsync(file, "MethodDeclaration");

        Assert.Equal(3, result.TotalMatches);
        Assert.All(result.Matches, m => Assert.True(m.Line > 0));
    }

    [Fact]
    public async Task FindBySyntaxKind_InvalidKind_ThrowsArgumentException()
    {
        var file = WriteCsFile("Any.cs", "namespace Test;");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _finder.FindBySyntaxKindAsync(file, "NotARealSyntaxKind"));
    }

    [Fact]
    public async Task FindBySyntaxKind_CaseInsensitive()
    {
        var file = WriteCsFile("Case.cs", """
            namespace Test;
            public class Case { public void M() { var x = 1; } }
            """);

        var lower = await _finder.FindBySyntaxKindAsync(file, "localdeclarationstatement");
        var upper = await _finder.FindBySyntaxKindAsync(file, "LocalDeclarationStatement");

        Assert.Equal(lower.TotalMatches, upper.TotalMatches);
    }

    // ─── ExpandFiles ──────────────────────────────────────────────────────────

    [Fact]
    public void ExpandFiles_DirectPath_ReturnsSingleFile()
    {
        var file = WriteCsFile("Direct.cs", "namespace Test;");

        var files = PatternFinder.ExpandFiles(file);

        Assert.Single(files);
        Assert.Equal(Path.GetFullPath(file), files[0]);
    }

    [Fact]
    public void ExpandFiles_NonExistentFile_ThrowsFileNotFoundException()
    {
        Assert.Throws<FileNotFoundException>(() =>
            PatternFinder.ExpandFiles(Path.Combine(_tempDir, "DoesNotExist.cs")));
    }

    [Fact]
    public void ExpandFiles_GlobPattern_ReturnsMatchingFiles()
    {
        WriteCsFile("A.cs", "namespace A;");
        WriteCsFile("B.cs", "namespace B;");
        WriteCsFile("C.txt", "not a cs file");

        // Use the temp dir as base with a glob
        var glob = Path.Combine(_tempDir, "*.cs");
        var files = PatternFinder.ExpandFiles(glob);

        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.EndsWith(".cs", f, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExpandFiles_SemicolonSeparated_ReturnsAllFiles()
    {
        var a = WriteCsFile("X.cs", "namespace X;");
        var b = WriteCsFile("Y.cs", "namespace Y;");

        var files = PatternFinder.ExpandFiles($"{a};{b}");

        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.EndsWith("X.cs", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, f => f.EndsWith("Y.cs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExpandFiles_SemicolonSeparated_DeduplicatesFiles()
    {
        var a = WriteCsFile("Dup.cs", "namespace Dup;");

        // Same file listed twice
        var files = PatternFinder.ExpandFiles($"{a};{a}");

        Assert.Single(files);
    }

    [Fact]
    public void ExpandFiles_SemicolonSeparated_MixedGlobAndPath()
    {
        var a = WriteCsFile("Single.cs", "namespace S;");
        WriteCsFile("Glob1.cs", "namespace G1;");
        WriteCsFile("Glob2.cs", "namespace G2;");
        var glob = Path.Combine(_tempDir, "Glob*.cs");

        var files = PatternFinder.ExpandFiles($"{a};{glob}");

        Assert.Equal(3, files.Count);
    }
}
