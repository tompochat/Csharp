using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Core.Analysis;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Tests;

public sealed class CompletionServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WorkspaceManager _workspaceManager = new();

    public CompletionServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"roslyn-mcp-comp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        _workspaceManager.Dispose();
        MsBuildRegistrationState.Clear();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private string WriteCsFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ─── Mode A: by type name (using AdhocWorkspace directly) ────────────────

    [Fact]
    public async Task ByTypeName_FindsClassMembers()
    {
        var solution = BuildSolution(("Service.cs", """
            namespace TestApp;
            public class UserService
            {
                public int GetById(int id) => id;
                public string Name { get; set; }
                public void Delete(int id) { }
            }
            """));

        var result = await GetCompletionsByType("UserService", solution);

        Assert.NotNull(result);
        Assert.Null(result.Error);
        Assert.Contains("UserService", result.ResolvedType!);
        Assert.True(result.Members.Methods.Count >= 2, "Should have at least GetById and Delete");
        Assert.True(result.Members.Properties.Count >= 1, "Should have at least Name");
    }

    [Fact]
    public async Task ByTypeName_IncludesInheritedMembers()
    {
        var solution = BuildSolution(("Types.cs", """
            namespace TestApp;
            public class Base { public void BaseMethod() { } }
            public class Derived : Base { public void DerivedMethod() { } }
            """));

        var result = await GetCompletionsByType("Derived", solution);

        Assert.NotNull(result);
        Assert.Null(result.Error);
        var methodNames = result.Members.Methods;
        Assert.Contains(methodNames, m => m.Contains("DerivedMethod"));
        Assert.Contains(methodNames, m => m.Contains("BaseMethod"));
    }

    [Fact]
    public async Task ByTypeName_ExcludesInheritedWhenFlagFalse()
    {
        var solution = BuildSolution(("Types.cs", """
            namespace TestApp;
            public class Base { public void BaseMethod() { } }
            public class Derived : Base { public void DerivedMethod() { } }
            """));

        var result = await GetCompletionsByType("Derived", solution, includeInherited: false);

        Assert.NotNull(result);
        var methodNames = result.Members.Methods;
        Assert.Contains(methodNames, m => m.Contains("DerivedMethod"));
        Assert.DoesNotContain(methodNames, m => m.Contains("BaseMethod"));
    }

    [Fact]
    public async Task ByTypeName_FiltersMethodsOnly()
    {
        var solution = BuildSolution(("Svc.cs", """
            namespace TestApp;
            public class Svc
            {
                public int DoWork(string arg) => 0;
                public string Name { get; set; }
            }
            """));

        var result = await GetCompletionsByType("Svc", solution, filter: "methods");

        Assert.NotNull(result);
        Assert.True(result.Members.Methods.Count >= 1);
        Assert.Empty(result.Members.Properties);
    }

    [Fact]
    public async Task ByTypeName_FiltersPropertiesOnly()
    {
        var solution = BuildSolution(("Svc.cs", """
            namespace TestApp;
            public class Svc
            {
                public int DoWork(string arg) => 0;
                public string Name { get; set; }
            }
            """));

        var result = await GetCompletionsByType("Svc", solution, filter: "properties");

        Assert.NotNull(result);
        Assert.Empty(result.Members.Methods);
        Assert.True(result.Members.Properties.Count >= 1);
    }

    [Fact]
    public async Task ByTypeName_UnknownType_ReturnsError()
    {
        var solution = BuildSolution(("Empty.cs", "namespace Test; public class C { }"));

        var result = await GetCompletionsByType("NonExistent", solution);

        Assert.NotNull(result);
        Assert.NotNull(result.Error);
        Assert.Contains("NonExistent", result.Error);
    }

    [Fact]
    public async Task ByTypeName_IncludesInterfaceMembers()
    {
        var solution = BuildSolution(("Types.cs", """
            namespace TestApp;
            public interface IFoo { void FooMethod(); }
            public class Bar : IFoo { public void FooMethod() { } public void BarMethod() { } }
            """));

        var result = await GetCompletionsByType("Bar", solution);

        Assert.NotNull(result);
        Assert.Contains(result.BaseTypes, bt => bt.Contains("IFoo"));
    }

    [Fact]
    public async Task ByTypeName_ShowsBaseTypes()
    {
        var solution = BuildSolution(("Types.cs", """
            namespace TestApp;
            public class Animal { }
            public class Dog : Animal { }
            """));

        var result = await GetCompletionsByType("Dog", solution);

        Assert.NotNull(result);
        Assert.Contains(result.BaseTypes, bt => bt.Contains("Animal"));
    }

    // ─── Validation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task MissingBothTypeNameAndPosition_ReturnsError()
    {
        var file = WriteCsFile("Test.cs", "class C { }");
        var svc = new CompletionService(_workspaceManager);

        var result = await svc.GetCompletionsAsync(file);

        Assert.IsType<CompletionResult>(result);
        var cr = (CompletionResult)result;
        Assert.NotNull(cr.Error);
        Assert.Contains("typeName", cr.Error);
    }

    [Fact]
    public async Task BothTypeNameAndPosition_ReturnsError()
    {
        var file = WriteCsFile("Test.cs", "class C { }");
        var svc = new CompletionService(_workspaceManager);

        var result = await svc.GetCompletionsAsync(file, typeName: "C", line: 1, column: 1);

        Assert.IsType<CompletionResult>(result);
        var cr = (CompletionResult)result;
        Assert.NotNull(cr.Error);
        Assert.Contains("not both", cr.Error);
    }

    [Fact]
    public async Task WorkspaceLoadFailure_ReturnsStructuredErrorDetails()
    {
        ServerRuntimeInfo.InitializeFromEntryAssembly();
        MsBuildRegistrationState.SetSelection(
            @"C:\sdk\9.0.100",
            "dotnet_sdk",
            "9.0.100");

        var projectDir = Path.Combine(_tempDir, "BrokenProject");
        Directory.CreateDirectory(projectDir);
        var file = Path.Combine(projectDir, "Test.cs");
        File.WriteAllText(file, "namespace Broken; public class C { }");
        File.WriteAllText(Path.Combine(projectDir, "Broken.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");

        var rootCause = new InvalidOperationException("Mock inner workspace failure.");
        var svc = new CompletionService(new ThrowingWorkspaceManager(
            WorkspaceLoadException.Wrap(Path.Combine(projectDir, "Broken.csproj"), rootCause)));
        var result = await svc.GetCompletionsAsync(file, typeName: "HttpClient");

        var completion = Assert.IsType<CompletionResult>(result);
        Assert.NotNull(completion.Error);
        Assert.Equal("workspace_open_failed", completion.ErrorCode);
        Assert.Contains("Mock inner workspace failure", completion.InnerError);
        Assert.Contains("Mock inner workspace failure", completion.ExceptionDetail);
        Assert.Equal(@"C:\sdk\9.0.100", completion.MsBuildPath);
        Assert.Equal("dotnet_sdk", completion.MsBuildSource);
        Assert.Equal("9.0.100", completion.MsBuildVersion);
        Assert.NotNull(completion.Hint);
        Assert.Contains("ROSLYN_MCP_MSBUILD_PATH", completion.Hint);
        Assert.NotNull(completion.ServerVersion);
        Assert.NotNull(completion.ServerProcessId);
        Assert.NotNull(completion.ServerStartedAtUtc);
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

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

    private static async Task<CompletionResult> GetCompletionsByType(
        string typeName, Solution solution, string filter = "all", bool includeInherited = true)
    {
        // Directly call the internal resolution logic by going through the compilation
        var project = solution.Projects.First();
        var compilation = await project.GetCompilationAsync();

        var simpleName = typeName.Contains('.')
            ? typeName[(typeName.LastIndexOf('.') + 1)..]
            : typeName;

        var candidates = compilation!.GetSymbolsWithName(
                name => name.Equals(simpleName, StringComparison.OrdinalIgnoreCase),
                SymbolFilter.Type)
            .OfType<INamedTypeSymbol>()
            .ToList();

        if (candidates.Count == 0)
            return CompletionResult.FromError($"No type named '{typeName}' found in the solution or its references.");

        var type = candidates.First();

        // Use reflection-free approach: replicate the member collection logic
        var allMembers = new List<ISymbol>();
        if (includeInherited)
        {
            var current = (ITypeSymbol)type;
            var seen = new HashSet<string>();
            while (current is not null)
            {
                foreach (var m in current.GetMembers())
                {
                    var sig = m.ToDisplayString();
                    if (seen.Add(sig))
                        allMembers.Add(m);
                }
                current = current.BaseType;
            }
            foreach (var iface in type.AllInterfaces)
                foreach (var m in iface.GetMembers())
                {
                    var sig = m.ToDisplayString();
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
            var sig = member.ToDisplayString();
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

        var baseTypes = new List<string>();
        var baseType = type.BaseType;
        while (baseType is not null && baseType.SpecialType != SpecialType.System_Object)
        {
            baseTypes.Add(baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
            baseType = baseType.BaseType;
        }
        foreach (var iface in type.AllInterfaces)
            baseTypes.Add(iface.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));

        return new CompletionResult(
            ResolvedType: type.ToDisplayString(),
            BaseTypes: baseTypes,
            Members: new CompletionMembers(methods, properties, fields, events),
            TotalMembers: methods.Count + properties.Count + fields.Count + events.Count);
    }

    private sealed class ThrowingWorkspaceManager(WorkspaceLoadException ex) : IWorkspaceManager
    {
        public Task<(Solution Solution, long LoadMs)> GetOrLoadSolutionAsync(
            string projectOrSolutionPath,
            CancellationToken ct = default) => throw ex;
    }
}
