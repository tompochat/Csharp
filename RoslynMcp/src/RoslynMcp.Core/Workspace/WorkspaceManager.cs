using System.Collections.Concurrent;
using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;

namespace RoslynMcp.Core.Workspace;

/// <summary>
/// Manages parsed SyntaxTrees and MSBuildWorkspace instances.
/// Phase 1: single-file SyntaxTree cache.
/// Phase 2: lazy MSBuildWorkspace loading for cross-file operations.
/// </summary>
public sealed class WorkspaceManager : IWorkspaceManager, IDisposable
{
    // ─── Phase 1: single-file SyntaxTree cache ───────────────────────────────

    private readonly record struct CacheKey(string FilePath, DateTime LastWriteTime);
    private readonly ConcurrentDictionary<string, (CacheKey Key, SyntaxTree Tree)> _treeCache = new();

    /// <summary>
    /// Returns a parsed <see cref="SyntaxTree"/> for the given file, using a cache
    /// keyed on the file path and last-write time.
    /// </summary>
    public async Task<SyntaxTree> GetSyntaxTreeAsync(string fullPath, CancellationToken ct = default)
    {
        var lastWrite = File.GetLastWriteTimeUtc(fullPath);
        var key = new CacheKey(fullPath, lastWrite);

        if (_treeCache.TryGetValue(fullPath, out var cached) && cached.Key == key)
            return cached.Tree;

        var sourceText = SourceText.From(await File.ReadAllTextAsync(fullPath, ct));
        var tree = CSharpSyntaxTree.ParseText(
            sourceText,
            options: new CSharpParseOptions(LanguageVersion.Latest),
            path: fullPath,
            cancellationToken: ct);

        _treeCache[fullPath] = (key, tree);
        return tree;
    }

    /// <summary>Invalidates the cached SyntaxTree for a file (call after writing a mutation).</summary>
    public void Invalidate(string fullPath) => _treeCache.TryRemove(fullPath, out _);

    /// <summary>
    /// Creates a minimal <see cref="CSharpCompilation"/> for a single file,
    /// adding basic .NET runtime references so semantic analysis works for common types.
    /// Cross-project references are not available in this mode.
    /// </summary>
    public async Task<(SyntaxTree tree, CSharpCompilation compilation)> GetSingleFileCompilationAsync(
        string fullPath, CancellationToken ct = default)
    {
        var tree = await GetSyntaxTreeAsync(fullPath, ct);
        var compilation = CSharpCompilation.Create(
            assemblyName: "RoslynMcpSingleFile",
            syntaxTrees: [tree],
            references: GetBasicReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return (tree, compilation);
    }

    private static MetadataReference[] GetBasicReferences()
    {
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string[] assemblies =
        [
            "System.Runtime.dll",
            "System.Collections.dll",
            "System.Linq.dll",
            "System.Threading.Tasks.dll",
            "System.Console.dll",
            "netstandard.dll",
        ];

        var refs = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        };

        foreach (var asm in assemblies)
        {
            var path = Path.Combine(runtimeDir, asm);
            if (File.Exists(path))
                refs.Add(MetadataReference.CreateFromFile(path));
        }

        return [.. refs];
    }

    // ─── Phase 2: MSBuildWorkspace cache ─────────────────────────────────────

    private readonly ConcurrentDictionary<string, (MSBuildWorkspace Workspace, Solution Solution)> _workspaceCache = new();
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    /// <summary>
    /// Loads (or returns the cached) <see cref="Solution"/> for the given .sln or .csproj path.
    /// The first call is slow (MSBuild project evaluation). Subsequent calls return the cached solution.
    /// The response from tools that trigger this will include a "workspaceLoadMs" field on cold starts.
    /// </summary>
    public async Task<(Solution Solution, long LoadMs)> GetOrLoadSolutionAsync(
        string projectOrSolutionPath, CancellationToken ct = default)
    {
        var key = Path.GetFullPath(projectOrSolutionPath);

        if (_workspaceCache.TryGetValue(key, out var cached))
            return (cached.Solution, 0);

        await _loadLock.WaitAsync(ct);
        var workspaceDiagnostics = new List<string>();
        try
        {
            // Double-check inside lock
            if (_workspaceCache.TryGetValue(key, out cached))
                return (cached.Solution, 0);

            var sw = System.Diagnostics.Stopwatch.StartNew();

            var workspace = MSBuildWorkspace.Create(new Dictionary<string, string>
            {
                // Perform a design-time build: resolve types and references without
                // executing build targets. Required for correct type resolution.
                ["DesignTimeBuild"] = "true",
            });
            using var workspaceFailedRegistration = workspace.RegisterWorkspaceFailedHandler(args =>
            {
                lock (workspaceDiagnostics)
                {
                    workspaceDiagnostics.Add($"{args.Diagnostic.Kind}: {args.Diagnostic.Message}");
                }
            });

            Solution solution;
            if (key.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
                solution = await workspace.OpenSolutionAsync(key, cancellationToken: ct);
            else
            {
                var project = await workspace.OpenProjectAsync(key, cancellationToken: ct);
                solution = project.Solution;
            }

            sw.Stop();
            _workspaceCache[key] = (workspace, solution);
            return (solution, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw WorkspaceLoadException.Wrap(key, ex, workspaceDiagnostics);
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <summary>
    /// Refreshes the solution by reloading it from disk.
    /// Clears the SyntaxTree cache for all files in the solution as well.
    /// Call this after a mutation tool writes changes to disk.
    /// </summary>
    public async Task RefreshSolutionAsync(string projectOrSolutionPath, CancellationToken ct = default)
    {
        var key = Path.GetFullPath(projectOrSolutionPath);
        if (_workspaceCache.TryRemove(key, out var entry))
        {
            // Clear SyntaxTree cache entries for files in this solution
            foreach (var project in entry.Solution.Projects)
                foreach (var doc in project.Documents)
                    if (doc.FilePath is not null)
                        _treeCache.TryRemove(doc.FilePath, out _);

            entry.Workspace.Dispose();
        }

        // Pre-load the refreshed solution
        await GetOrLoadSolutionAsync(projectOrSolutionPath, ct);
    }

    /// <summary>Disposes all cached workspaces.</summary>
    public void Dispose()
    {
        foreach (var entry in _workspaceCache.Values)
            entry.Workspace.Dispose();
        _workspaceCache.Clear();
    }
}
