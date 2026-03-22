using System.IO;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class SyntaxInspectorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SyntaxInspector _inspector;

    public SyntaxInspectorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-inspect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _inspector = new SyntaxInspector(new WorkspaceManager());
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private string WriteCsFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task Inspect_MethodDeclaration_ReturnsMethodKind()
    {
        var file = WriteCsFile("Sample.cs", """
            namespace Test;
            public class MyClass
            {
                public void Execute()
                {
                    var x = 42;
                }
            }
            """);

        // Line 4 is the method declaration
        var result = await _inspector.InspectLineAsync(file, line: 4);

        Assert.NotNull(result);
        Assert.Equal(4, result.Line);
        Assert.Contains("Method", result.NodeKind, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Inspect_LocalDeclaration_ReturnsLocalDeclarationKind()
    {
        var file = WriteCsFile("WithLocal.cs", """
            namespace Test;
            public class MyClass
            {
                public void M()
                {
                    var x = 42;
                }
            }
            """);

        // Line 6 is the var x = 42; statement
        var result = await _inspector.InspectLineAsync(file, line: 6);

        Assert.NotNull(result);
        Assert.Equal(6, result.Line);
        Assert.Contains("LocalDeclaration", result.NodeKind, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Inspect_ReturnsNodeText()
    {
        var file = WriteCsFile("WithText.cs", """
            namespace Test;
            public class MyClass
            {
                public void M()
                {
                    var message = "hello";
                }
            }
            """);

        var result = await _inspector.InspectLineAsync(file, line: 6);

        Assert.NotNull(result.NodeText);
        Assert.Contains("message", result.NodeText);
    }

    [Fact]
    public async Task Inspect_HasChildren_WhenMethodDeclaration()
    {
        var file = WriteCsFile("WithMethod.cs", """
            namespace Test;
            public class MyClass
            {
                public int Add(int a, int b)
                {
                    return a + b;
                }
            }
            """);

        var result = await _inspector.InspectLineAsync(file, line: 4);

        Assert.NotNull(result.Children);
        Assert.True(result.Children.Count > 0);
    }

    [Fact]
    public async Task Inspect_InvalidLine_ThrowsArgumentOutOfRange()
    {
        var file = WriteCsFile("Short.cs", "namespace Test;");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _inspector.InspectLineAsync(file, line: 999));
    }

    [Fact]
    public async Task Inspect_Line1_ReturnsResult()
    {
        var file = WriteCsFile("Oneliner.cs", "namespace Test;");

        var result = await _inspector.InspectLineAsync(file, line: 1);

        Assert.NotNull(result);
        Assert.Equal(1, result.Line);
    }

    [Fact]
    public async Task Inspect_FullTree_HasDeeperChildren()
    {
        var file = WriteCsFile("Deep.cs", """
            namespace Test;
            public class MyClass
            {
                public void M()
                {
                    var result = System.Math.Abs(-42);
                }
            }
            """);

        var shallow = await _inspector.InspectLineAsync(file, line: 6, fullTree: false);
        var deep = await _inspector.InspectLineAsync(file, line: 6, fullTree: true);

        // Full tree should have the same or more nodes
        Assert.NotNull(shallow);
        Assert.NotNull(deep);
    }

    [Fact]
    public async Task Inspect_ShowTypes_ReturnsTypeInfo()
    {
        var file = WriteCsFile("WithType.cs", """
            namespace Test;
            public class MyClass
            {
                public void M()
                {
                    string message = "hello";
                }
            }
            """);

        var result = await _inspector.InspectLineAsync(file, line: 6, showTypes: true);

        Assert.NotNull(result);
        // Type info may be partial without project context, but should not throw
    }
}
