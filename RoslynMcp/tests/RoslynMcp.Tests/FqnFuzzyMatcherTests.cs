using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Core.Resolution;
using Xunit;

namespace RoslynMcp.Tests;

/// <summary>
/// Tests for FqnFuzzyMatcher using an in-memory AdhocWorkspace (no MSBuild required).
/// </summary>
public sealed class FqnFuzzyMatcherTests
{
    private readonly FqnFuzzyMatcher _matcher = new();

    private static Solution BuildSolution(params (string FileName, string Code)[] files)
    {
        var workspace = new AdhocWorkspace();
        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Default,
            name: "TestProject",
            assemblyName: "TestAssembly",
            language: LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var project = workspace.AddProject(projectInfo);

        foreach (var (fileName, code) in files)
        {
            var docInfo = DocumentInfo.Create(
                DocumentId.CreateNewId(project.Id),
                name: fileName,
                sourceCodeKind: SourceCodeKind.Regular,
                loader: TextLoader.From(TextAndVersion.Create(
                    SourceText.From(code), VersionStamp.Default, fileName)));
            workspace.AddDocument(docInfo);
        }

        return workspace.CurrentSolution;
    }

    [Fact]
    public async Task Resolve_ExactSimpleName_FindsMethod()
    {
        var solution = BuildSolution(("Service.cs", """
            namespace MyApp.Services;
            public class UserService
            {
                public User GetById(int id) => null!;
            }
            """));

        var result = await _matcher.ResolveAsync("GetById", solution);

        Assert.True(result.IsResolved, $"Expected resolved, got: {result.ErrorMessage}");
        Assert.Contains("GetById", result.Symbol!.ToDisplayString());
    }

    [Fact]
    public async Task Resolve_PartialFqn_FindsUniqueMethod()
    {
        var solution = BuildSolution(("Service.cs", """
            namespace MyApp.Services;
            public class UserService
            {
                public object GetById(int id) => null!;
            }
            """));

        var result = await _matcher.ResolveAsync("UserService.GetById", solution);

        Assert.True(result.IsResolved, $"Expected resolved, got: {result.ErrorMessage}");
        Assert.Contains("UserService", result.Symbol!.ToDisplayString());
    }

    [Fact]
    public async Task Resolve_UnknownName_ReturnsNotFound()
    {
        var solution = BuildSolution(("Empty.cs", "namespace Test; public class C { }"));

        var result = await _matcher.ResolveAsync("NonExistentMethod", solution);

        Assert.True(result.IsNotFound);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task Resolve_AmbiguousName_ReturnsCandidates()
    {
        var solution = BuildSolution(("Services.cs", """
            namespace MyApp;
            public class UserService { public object GetById(int id) => null!; }
            public class OrderService { public object GetById(int id) => null!; }
            """));

        var result = await _matcher.ResolveAsync("GetById", solution);

        // Two classes have GetById — should be ambiguous
        Assert.True(result.IsAmbiguous, $"Expected ambiguous, but got: resolved={result.IsResolved}, notFound={result.IsNotFound}");
        Assert.NotNull(result.Ambiguous);
        Assert.True(result.Ambiguous!.Candidates.Count >= 2);
    }

    [Fact]
    public async Task Resolve_CaseInsensitive_FindsMethod()
    {
        var solution = BuildSolution(("Svc.cs", """
            namespace Test;
            public class MyService { public void DoWork() { } }
            """));

        var result = await _matcher.ResolveAsync("dowork", solution);

        Assert.True(result.IsResolved, $"Expected resolved, got: {result.ErrorMessage}");
    }

    [Fact]
    public async Task Resolve_ClassSymbol_Resolves()
    {
        var solution = BuildSolution(("Model.cs", """
            namespace MyApp.Models;
            public class UserProfile { }
            """));

        var result = await _matcher.ResolveAsync("UserProfile", solution);

        Assert.True(result.IsResolved, $"Expected resolved, got: {result.ErrorMessage}");
        Assert.Contains("UserProfile", result.Symbol!.ToDisplayString());
    }
}
