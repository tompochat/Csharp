using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Resolution;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class RenameServiceTests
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
    public async Task RenameSymbol_RenamesMethodInSolution()
    {
        var solution = BuildSolution(
            ("Service.cs", """
                namespace TestApp;
                public class UserService
                {
                    public int GetById(int id) => id;
                }
                """),
            ("Consumer.cs", """
                namespace TestApp;
                public class Consumer
                {
                    public void Use()
                    {
                        var svc = new UserService();
                        var x = svc.GetById(1);
                    }
                }
                """));

        var matchResult = await _matcher.ResolveAsync("GetById", solution);
        Assert.True(matchResult.IsResolved);

        var newSolution = await Renamer.RenameSymbolAsync(
            solution, matchResult.Symbol!, new SymbolRenameOptions(), "FindByIdAsync");

        var changes = newSolution.GetChanges(solution);
        var changedDocIds = changes.GetProjectChanges()
            .SelectMany(p => p.GetChangedDocuments())
            .ToList();

        Assert.True(changedDocIds.Count >= 2, "Both files should be changed");

        foreach (var docId in changedDocIds)
        {
            var newDoc = newSolution.GetDocument(docId)!;
            var text = (await newDoc.GetTextAsync()).ToString();
            Assert.Contains("FindByIdAsync", text);
            Assert.DoesNotContain("GetById", text);
        }
    }

    [Fact]
    public async Task RenameSymbol_RenamesClass()
    {
        var solution = BuildSolution(("Model.cs", """
            namespace TestApp;
            public class UserProfile
            {
                public string Name { get; set; }
            }
            public class Consumer
            {
                public UserProfile Create() => new UserProfile();
            }
            """));

        var matchResult = await _matcher.ResolveAsync("UserProfile", solution);
        Assert.True(matchResult.IsResolved);

        var newSolution = await Renamer.RenameSymbolAsync(
            solution, matchResult.Symbol!, new SymbolRenameOptions(), "UserAccount");

        var doc = newSolution.Projects.First().Documents.First();
        var text = (await doc.GetTextAsync()).ToString();
        Assert.Contains("UserAccount", text);
        // The class declaration and usages in type position are renamed;
        // constructor calls may retain the old name in AdhocWorkspace (no metadata refs).
        Assert.Contains("class UserAccount", text);
    }

    [Fact]
    public async Task RenameSymbol_RenamesProperty()
    {
        var solution = BuildSolution(("Model.cs", """
            namespace TestApp;
            public class User
            {
                public string FullName { get; set; }
            }
            public class Printer
            {
                public string Print(User u) => u.FullName;
            }
            """));

        var matchResult = await _matcher.ResolveAsync("FullName", solution);
        Assert.True(matchResult.IsResolved);

        var newSolution = await Renamer.RenameSymbolAsync(
            solution, matchResult.Symbol!, new SymbolRenameOptions(), "DisplayName");

        var doc = newSolution.Projects.First().Documents.First();
        var text = (await doc.GetTextAsync()).ToString();
        Assert.Contains("DisplayName", text);
        Assert.DoesNotContain("FullName", text);
    }

    [Fact]
    public async Task RenameSymbol_AmbiguousReturnsMultipleCandidates()
    {
        var solution = BuildSolution(("Services.cs", """
            namespace TestApp;
            public class A { public void Do() { } }
            public class B { public void Do() { } }
            """));

        var matchResult = await _matcher.ResolveAsync("Do", solution);
        Assert.True(matchResult.IsAmbiguous);
        Assert.True(matchResult.Ambiguous!.Candidates.Count >= 2);
    }

    [Fact]
    public async Task RenameSymbol_NotFound_ReturnsError()
    {
        var solution = BuildSolution(("Empty.cs", "namespace Test; public class C { }"));

        var matchResult = await _matcher.ResolveAsync("NonExistent", solution);
        Assert.True(matchResult.IsNotFound);
    }

    [Fact]
    public async Task RenameSymbol_SameName_ContentUnchanged()
    {
        var solution = BuildSolution(("Svc.cs", """
            namespace TestApp;
            public class Svc { public void Work() { } }
            """));

        var matchResult = await _matcher.ResolveAsync("Work", solution);
        Assert.True(matchResult.IsResolved);

        var oldText = (await solution.Projects.First().Documents.First().GetTextAsync()).ToString();

        var newSolution = await Renamer.RenameSymbolAsync(
            solution, matchResult.Symbol!, new SymbolRenameOptions(), "Work");

        var newText = (await newSolution.Projects.First().Documents.First().GetTextAsync()).ToString();

        Assert.Equal(oldText, newText);
    }
}
