using System.IO;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Tests;

/// <summary>
/// End-to-end pipeline tests that chain multiple Core services together,
/// mirroring the agent workflows described in docs/agent-skill.md.
/// Tests that invoke dotnet build are slower (~5–15 s) but exercise the full stack.
/// </summary>
public sealed class EndToEndTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WorkspaceManager _ws;
    private readonly PatternFinder _finder;
    private readonly TransformService _transform;
    private readonly VerifyBuildService _build;

    public EndToEndTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _ws = new WorkspaceManager();
        _finder = new PatternFinder(_ws);
        _transform = new TransformService(_ws);
        _build = new VerifyBuildService();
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

    // ─── Workflow 1: Find then Transform ──────────────────────────────────────

    [Fact]
    public async Task FindThenTransform_CallSitesBecomePaged_ThenTransformed()
    {
        // Arrange — 3 call sites in one file
        var file = WriteCsFile("Service.cs", """
            namespace Test;
            public class Repo { public int GetById(int id) => id; }
            public class Service
            {
                private readonly Repo _repo = new();
                public int A() => _repo.GetById(1);
                public int B() => _repo.GetById(2);
                public int C() => _repo.GetById(3);
            }
            """);

        // Step 1: discover scope with find
        var findResult = await _finder.FindByMethodCallAsync(file, "GetById");
        Assert.Equal(3, findResult.TotalMatches);

        // Step 2: transform (dryRun=true) — preview only
        var dryResult = await _transform.TransformAsync(
            file, "{obj}.GetById({id})", "{obj}.Find({id})", dryRun: true);
        Assert.Equal(3, dryResult.TotalMatches);
        Assert.Null(dryResult.Error);
        var originalText = File.ReadAllText(file);
        Assert.Contains("GetById", originalText); // dryRun must not write

        // Step 3: transform for real
        var liveResult = await _transform.TransformAsync(
            file, "{obj}.GetById({id})", "{obj}.Find({id})", dryRun: false);
        Assert.Equal(3, liveResult.TotalMatches);
        Assert.Null(liveResult.Error);

        // Step 4: verify the call sites were rewritten
        // Note: the method *declaration* (public int GetById(int id) => ...) stays unchanged.
        // Only call sites (_repo.GetById(1) etc.) are replaced.
        var newText = File.ReadAllText(file);
        Assert.Contains("Find(", newText);
    }

    [Fact]
    public async Task DryRunTransform_NeverModifiesFile()
    {
        var file = WriteCsFile("Dry.cs", """
            namespace Test;
            public class C { public int X => SomeMethod(1); private int SomeMethod(int x) => x; }
            """);
        var before = File.ReadAllText(file);

        var result = await _transform.TransformAsync(
            file, "SomeMethod({x})", "OtherMethod({x})", dryRun: true);

        Assert.Equal(1, result.TotalMatches);
        Assert.Equal(before, File.ReadAllText(file));
    }

    // ─── Workflow 2: Transform then VerifyBuild ───────────────────────────────

    [Fact]
    public async Task TransformThenVerifyBuild_ValidProject_BuildsAfterTransform()
    {
        WriteCsproj();
        var file = WriteCsFile("Calc.cs", """
            namespace Test;
            public class Calc
            {
                public int Double(int x) => x * 2;
                public int A() => Double(1);
                public int B() => Double(2);
            }
            """);

        // Transform: rename Double → Triple (change the body too so it still compiles)
        // We only rename the call sites here; the declaration stays as is.
        var transformResult = await _transform.TransformAsync(
            file, "Double({x})", "Double({x} + {x})", dryRun: false);
        Assert.Equal(2, transformResult.TotalMatches);
        Assert.Null(transformResult.Error);

        // Verify: the project should still build (expression is still valid C#)
        var buildResult = await _build.VerifyBuildAsync(file);
        Assert.Null(buildResult.Error);
        Assert.True(buildResult.Success,
            $"Build failed after transform: {string.Join(", ", buildResult.Errors.Select(e => e.Code))}");
        Assert.Equal(0, buildResult.ErrorCount);
    }

    [Fact]
    public async Task TransformThenVerifyBuild_BrokenTransform_ReportsErrors()
    {
        WriteCsproj();
        var file = WriteCsFile("Bad.cs", """
            namespace Test;
            public class Bad
            {
                public int GetValue() => 42;
                public int Use() => GetValue();
            }
            """);

        // Transform to something that won't compile (call a non-existent method)
        var transformResult = await _transform.TransformAsync(
            file, "GetValue()", "NonExistentMethod()", dryRun: false);
        Assert.Equal(1, transformResult.TotalMatches);

        // Build should now fail
        var buildResult = await _build.VerifyBuildAsync(file);
        Assert.Null(buildResult.Error);
        Assert.False(buildResult.Success);
        Assert.True(buildResult.ErrorCount > 0);
        Assert.All(buildResult.Errors, e =>
        {
            Assert.NotEmpty(e.Code);    // e.g. CS0103
            Assert.True(e.Line > 0);
            Assert.NotEmpty(e.Message);
        });
    }

    // ─── Workflow 3: Multi-file glob Transform + VerifyBuild ──────────────────

    [Fact]
    public async Task MultiFileGlob_TransformsAllMatchingFiles()
    {
        // Uses member-access pattern (the proven code path) to specifically test glob expansion.
        var a = WriteCsFile("A.cs", """
            namespace Test;
            public class A { void M(IRepo r) { r.GetById(1); } }
            """);
        var b = WriteCsFile("B.cs", """
            namespace Test;
            public class B { void M(IRepo r) { r.GetById(2); } }
            """);
        WriteCsFile("C.txt", "not a cs file"); // should be excluded

        var glob = Path.Combine(_tempDir, "*.cs");
        var result = await _transform.TransformAsync(
            glob, "{obj}.GetById({id})", "{obj}.FindByIdAsync({id})", dryRun: false);

        Assert.Equal(2, result.TotalMatches);
        Assert.Equal(2, result.FilesAffected);
        Assert.Null(result.Error);

        Assert.Contains("FindByIdAsync(1)", File.ReadAllText(a));
        Assert.Contains("FindByIdAsync(2)", File.ReadAllText(b));
    }

    [Fact]
    public async Task SemicolonSeparatedFiles_TransformsBothFiles()
    {
        var a = WriteCsFile("X.cs", """
            namespace Test;
            public class X { void M(IRepo r) { r.OldMethod(1); } }
            """);
        var b = WriteCsFile("Y.cs", """
            namespace Test;
            public class Y { void M(IRepo r) { r.OldMethod(2); } }
            """);

        var result = await _transform.TransformAsync(
            $"{a};{b}", "{obj}.OldMethod({id})", "{obj}.NewMethod({id})", dryRun: false);

        Assert.Equal(2, result.TotalMatches);
        Assert.Contains("NewMethod(1)", File.ReadAllText(a));
        Assert.Contains("NewMethod(2)", File.ReadAllText(b));
    }

    // ─── Workflow 4: Find + VerifyBuild (no transform) ────────────────────────

    [Fact]
    public async Task FindAndBuild_CleanProject_NoErrorsAndExpectedMatches()
    {
        WriteCsproj();
        var file = WriteCsFile("Clean.cs", """
            namespace Test;
            public class Clean
            {
                public int Compute(int x) => x * x;
                public int A() => Compute(3);
                public int B() => Compute(4);
            }
            """);

        // Find all call sites
        var findResult = await _finder.FindByMethodCallAsync(file, "Compute");
        Assert.Equal(2, findResult.TotalMatches);

        // Verify it builds clean
        var buildResult = await _build.VerifyBuildAsync(file);
        Assert.Null(buildResult.Error);
        Assert.True(buildResult.Success);
        Assert.Equal(0, buildResult.ErrorCount);
    }

    // ─── Workflow 5: Pagination across transform results ──────────────────────

    [Fact]
    public async Task Pagination_DryRunTransform_AllPagesCoversAllMatches()
    {
        // 6 call sites
        var file = WriteCsFile("Paged.cs", """
            namespace Test;
            public class Paged
            {
                private int Wrap(int x) => x;
                public int A() => Wrap(1);
                public int B() => Wrap(2);
                public int C() => Wrap(3);
                public int D() => Wrap(4);
                public int E() => Wrap(5);
                public int F() => Wrap(6);
            }
            """);

        var page1 = await _transform.TransformAsync(file, "Wrap({x})", "Wrap({x} + 0)", dryRun: true, maxResults: 3, offset: 0);
        var page2 = await _transform.TransformAsync(file, "Wrap({x})", "Wrap({x} + 0)", dryRun: true, maxResults: 3, offset: 3);

        Assert.Equal(6, page1.TotalMatches);
        Assert.Equal(3, page1.Returned);
        Assert.True(page1.HasMore);

        Assert.Equal(6, page2.TotalMatches);
        Assert.Equal(3, page2.Returned);
        Assert.False(page2.HasMore);

        // File unchanged (dryRun)
        Assert.DoesNotContain("+ 0", File.ReadAllText(file));
    }

    // ─── Workflow 6: VerifyBuild — direct .csproj path ────────────────────────

    [Fact]
    public async Task VerifyBuild_DirectCsprojPath_ValidProject_Succeeds()
    {
        var csproj = WriteCsproj();
        WriteCsFile("Main.cs", """
            namespace Test;
            public class Main { public int X => 1; }
            """);

        var result = await _build.VerifyBuildAsync(csproj);
        Assert.Null(result.Error);
        Assert.True(result.Success);
        Assert.Equal(0, result.ErrorCount);
    }
}
