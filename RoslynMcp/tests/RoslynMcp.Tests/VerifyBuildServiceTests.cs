using System.IO;
using RoslynMcp.Core.Analysis;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class VerifyBuildServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly VerifyBuildService _service = new();

    public VerifyBuildServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private string WriteCsFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string WriteCsproj(string name = "Test.csproj")
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        return path;
    }

    // ─── ParseDiagnostics unit tests (no I/O, no dotnet build) ───────────────

    [Fact]
    public void ParseDiagnostics_ErrorLine_ParsedCorrectly()
    {
        var output = @"C:\path\to\File.cs(10,5): error CS0103: The name 'x' does not exist in the current context [C:\path\Project.csproj]";

        var items = VerifyBuildService.ParseDiagnostics(output);

        Assert.Single(items);
        Assert.Equal("error", items[0].Severity);
        Assert.Equal("CS0103", items[0].Code);
        Assert.Equal(10, items[0].Line);
        Assert.Equal(5, items[0].Column);
        Assert.Contains("does not exist", items[0].Message);
    }

    [Fact]
    public void ParseDiagnostics_WarningLine_ParsedCorrectly()
    {
        var output = @"C:\path\File.cs(3,1): warning CS8600: Converting null literal or possible null value to non-nullable type. [Proj.csproj]";

        var items = VerifyBuildService.ParseDiagnostics(output);

        Assert.Single(items);
        Assert.Equal("warning", items[0].Severity);
        Assert.Equal("CS8600", items[0].Code);
        Assert.Equal(3, items[0].Line);
    }

    [Fact]
    public void ParseDiagnostics_MultipleLines_AllParsed()
    {
        var output = """
            C:\A.cs(1,1): error CS0103: Name not found [P.csproj]
            C:\B.cs(2,3): warning CS8600: Null conversion [P.csproj]
            C:\C.cs(5,2): error CS0246: Type not found [P.csproj]
            """;

        var items = VerifyBuildService.ParseDiagnostics(output);

        Assert.Equal(3, items.Count);
        Assert.Equal(2, items.Count(i => i.Severity == "error"));
        Assert.Equal(1, items.Count(i => i.Severity == "warning"));
    }

    [Fact]
    public void ParseDiagnostics_EmptyOutput_ReturnsEmpty()
    {
        var items = VerifyBuildService.ParseDiagnostics("");
        Assert.Empty(items);
    }

    [Fact]
    public void ParseDiagnostics_NonDiagnosticLines_Ignored()
    {
        var output = """
            Build started...
            Restoring packages...
            Build succeeded.
              0 Warning(s)
              0 Error(s)
            """;

        var items = VerifyBuildService.ParseDiagnostics(output);
        Assert.Empty(items);
    }

    [Fact]
    public void ParseDiagnostics_WithoutProjectBracket_StillParsed()
    {
        // Some MSBuild versions omit the trailing [project] reference
        var output = "C:\\path\\File.cs(7,12): error CS0117: 'Foo' does not contain 'Bar'";

        var items = VerifyBuildService.ParseDiagnostics(output);

        Assert.Single(items);
        Assert.Equal("CS0117", items[0].Code);
        Assert.Equal(7, items[0].Line);
    }

    // ─── Service-level validation tests (no dotnet build invoked) ────────────

    [Fact]
    public async Task VerifyBuild_FileNotFound_ReturnsError()
    {
        var result = await _service.VerifyBuildAsync(
            Path.Combine(_tempDir, "DoesNotExist.cs"));

        Assert.NotNull(result.Error);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task VerifyBuild_NonCsFile_ReturnsError()
    {
        var file = Path.Combine(_tempDir, "File.txt");
        File.WriteAllText(file, "hello");

        var result = await _service.VerifyBuildAsync(file);

        Assert.NotNull(result.Error);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task VerifyBuild_NoProjectFile_ReturnsError()
    {
        // Isolated dir with no .csproj ancestor
        var isolatedDir = Path.Combine(Path.GetTempPath(), $"isolated-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolatedDir);
        try
        {
            var file = Path.Combine(isolatedDir, "Test.cs");
            File.WriteAllText(file, "namespace Test; public class C { }");

            var result = await _service.VerifyBuildAsync(file);

            Assert.NotNull(result.Error);
            Assert.Contains("project", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(isolatedDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyBuild_DirectCsprojPath_Accepted()
    {
        var csproj = WriteCsproj();
        WriteCsFile("Valid.cs", "namespace Test; public class C { }");

        // Just verify it doesn't return a "file not found" or "no project" error —
        // the actual build might succeed or fail depending on SDK availability.
        var result = await _service.VerifyBuildAsync(csproj);

        Assert.Null(result.Error); // Service-level error should be null (dotnet build was invoked)
        Assert.Equal(csproj, result.ProjectPath);
    }

    // ─── Integration tests (invoke dotnet build) ──────────────────────────────

    [Fact]
    public async Task VerifyBuild_ValidProject_Succeeds()
    {
        WriteCsproj();
        var file = WriteCsFile("Valid.cs", "namespace Test; public class C { public int X => 42; }");

        var result = await _service.VerifyBuildAsync(file);

        Assert.Null(result.Error);
        Assert.True(result.Success, $"Expected success but got errors: {string.Join(", ", result.Errors.Select(e => e.Code))}");
        Assert.Equal(0, result.ErrorCount);
    }

    [Fact]
    public async Task VerifyBuild_ProjectWithError_ReturnsStructuredErrors()
    {
        WriteCsproj();
        // CS0103: name 'undefinedVariable' does not exist
        var file = WriteCsFile("Bad.cs", """
            namespace Test;
            public class C
            {
                public int X => undefinedVariable;
            }
            """);

        var result = await _service.VerifyBuildAsync(file);

        Assert.Null(result.Error);
        Assert.False(result.Success);
        Assert.True(result.ErrorCount > 0, "Expected at least one error");
        Assert.All(result.Errors, e =>
        {
            Assert.NotEmpty(e.Code);
            Assert.True(e.Line > 0);
            Assert.NotEmpty(e.Message);
        });
    }
}
