using System.IO;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class DiagnosticsServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WorkspaceManager _workspaceManager;
    private readonly DiagnosticsService _service;

    public DiagnosticsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _workspaceManager = new WorkspaceManager();
        _service = new DiagnosticsService(_workspaceManager);
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private string WriteCsFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task GetDiagnostics_NoErrors_ReturnsEmpty()
    {
        var file = WriteCsFile("Clean.cs", """
            namespace Test;
            public class MyClass
            {
                public int Value { get; set; }
            }
            """);

        var result = await _service.GetDiagnosticsAsync(file);

        Assert.Equal(0, result.Total);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task GetDiagnostics_SyntaxError_ReturnsError()
    {
        var file = WriteCsFile("Broken.cs", """
            namespace Test;
            public class MyClass
            {
                public void Broken( // missing closing paren and body
            }
            """);

        var result = await _service.GetDiagnosticsAsync(file, severity: "error");

        Assert.True(result.Total > 0);
        Assert.All(result.Diagnostics, d => Assert.Equal("error", d.Severity));
    }

    [Fact]
    public async Task GetDiagnostics_FilterBySeverity_OnlyReturnsMatching()
    {
        var file = WriteCsFile("WithWarning.cs", """
            namespace Test;
            #pragma warning disable CS8019
            using System.Linq;
            public class MyClass { }
            """);

        // With no filter, any diagnostics present are returned
        var all = await _service.GetDiagnosticsAsync(file);
        var warnings = await _service.GetDiagnosticsAsync(file, severity: "warning");
        var errors = await _service.GetDiagnosticsAsync(file, severity: "error");

        Assert.True(warnings.Total <= all.Total);
        Assert.True(errors.Total <= all.Total);
        Assert.All(warnings.Diagnostics, d => Assert.Equal("warning", d.Severity));
        Assert.All(errors.Diagnostics, d => Assert.Equal("error", d.Severity));
    }

    [Fact]
    public async Task GetDiagnostics_Pagination_RespectsOffsetAndMax()
    {
        // Create a file with multiple errors
        var file = WriteCsFile("ManyErrors.cs", """
            namespace Test;
            public class MyClass
            {
                public void M()
                {
                    UndeclaredVar1 x = null;
                    UndeclaredVar2 y = null;
                    UndeclaredVar3 z = null;
                }
            }
            """);

        var page1 = await _service.GetDiagnosticsAsync(file, maxResults: 2, offset: 0);
        var page2 = await _service.GetDiagnosticsAsync(file, maxResults: 2, offset: 2);

        Assert.Equal(2, page1.Returned);
        Assert.Equal(page1.Total, page2.Total); // total is consistent across pages
        if (page2.Total > 2)
            Assert.True(page2.Returned > 0);
    }

    [Fact]
    public async Task GetDiagnostics_FilterByDiagnosticId_OnlyReturnsMatching()
    {
        var file = WriteCsFile("WithUndeclared.cs", """
            namespace Test;
            public class MyClass
            {
                public void M() { var x = UndeclaredType.Method(); }
            }
            """);

        var result = await _service.GetDiagnosticsAsync(file, diagnosticId: "CS0103");

        // CS0103 = "The name 'X' does not exist in the current context"
        // All returned diagnostics must match the requested ID
        Assert.All(result.Diagnostics, d =>
            Assert.Equal("CS0103", d.Id, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetDiagnostics_NonExistentFile_ThrowsFileNotFoundException()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            _service.GetDiagnosticsAsync("/non/existent/file.cs"));
    }

    [Fact]
    public async Task GetDiagnostics_NonCsFile_ThrowsArgumentException()
    {
        var txtFile = Path.Combine(_tempDir, "test.txt");
        File.WriteAllText(txtFile, "hello");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.GetDiagnosticsAsync(txtFile));
    }

    [Fact]
    public async Task GetDiagnostics_DiagnosticsHaveLineNumbers()
    {
        var file = WriteCsFile("LineNumbers.cs", """
            namespace Test;
            public class MyClass
            {
                public void M()
                {
                    DoesNotExist();
                }
            }
            """);

        var result = await _service.GetDiagnosticsAsync(file);

        Assert.True(result.Total > 0);
        Assert.All(result.Diagnostics, d => Assert.True(d.Location.Line > 0));
    }
}
