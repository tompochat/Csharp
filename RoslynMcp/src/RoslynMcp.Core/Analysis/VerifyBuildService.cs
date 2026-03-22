using System.IO;
using System.Text.RegularExpressions;
using RoslynMcp.Core.Models;
using RoslynMcp.Core.Output;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Analysis;

public sealed class VerifyBuildService
{
    // Matches lines like:
    //   C:\path\file.cs(10,5): error CS0103: The name 'x' does not exist [Project.csproj]
    //   C:\path\file.cs(10,5): warning CS0612: 'Foo' is obsolete [Project.csproj]
    // The trailing "[project]" reference is optional (MSBuild sometimes omits it).
    private static readonly Regex DiagnosticRegex = new(
        @"^(?<file>.+?)\((?<line>\d+),(?<col>\d+)\)\s*:\s*(?<severity>error|warning)\s+(?<code>\w+)\s*:\s*(?<message>.+?)(?:\s+\[.+?\])?$",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>
    /// Runs <c>dotnet build</c> on the project discovered from <paramref name="fileOrProject"/>
    /// and returns all errors and warnings in structured form.
    /// </summary>
    /// <param name="fileOrProject">
    /// A <c>.cs</c> file (nearest <c>.csproj</c>/<c>.sln</c> is auto-discovered),
    /// or a direct path to a <c>.csproj</c> or <c>.sln</c> file.
    /// </param>
    public async Task<VerifyBuildResult> VerifyBuildAsync(
        string fileOrProject,
        string? configuration = null,
        CancellationToken ct = default)
    {
        // Resolve to a .csproj or .sln
        string? projectPath;
        if (fileOrProject.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
            fileOrProject.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
        {
            projectPath = Path.GetFullPath(fileOrProject);
            if (!File.Exists(projectPath))
                return Fail(projectPath, $"Project file not found: {projectPath}");
        }
        else
        {
            // Treat as a .cs file — validate, then discover project
            try
            {
                fileOrProject = WorkspaceDiscovery.ValidateCsFile(fileOrProject);
            }
            catch (Exception ex)
            {
                return Fail(fileOrProject, ex.Message);
            }

            projectPath = WorkspaceDiscovery.FindNearestProjectOrSolution(fileOrProject);
            if (projectPath is null)
                return Fail(fileOrProject,
                    "Could not find a .csproj or .sln. Provide a file inside a C# project.");
        }

        var args = new List<string> { "build", projectPath, "--no-incremental", "--nologo" };
        if (configuration is not null)
            args.AddRange(["-c", configuration]);

        var proc = await ProcessRunner.RunAsync("dotnet", args, ct: ct);
        var combined = proc.Stdout + "\n" + proc.Stderr;

        var all = ParseDiagnostics(combined);
        var errors = all.Where(d => d.Severity == "error").ToList();
        var warnings = all.Where(d => d.Severity == "warning").ToList();

        return new VerifyBuildResult(
            Success: proc.ExitCode == 0,
            ErrorCount: errors.Count,
            WarningCount: warnings.Count,
            ProjectPath: projectPath,
            Errors: errors,
            Warnings: warnings,
            Error: null);
    }

    /// <summary>
    /// Parses <c>dotnet build</c> stdout/stderr into structured diagnostics.
    /// Exposed as <c>internal</c> for unit testing the regex without invoking the build.
    /// </summary>
    public static List<BuildDiagnostic> ParseDiagnostics(string output)
    {
        var items = new List<BuildDiagnostic>();
        foreach (Match m in DiagnosticRegex.Matches(output))
        {
            items.Add(new BuildDiagnostic(
                File: m.Groups["file"].Value.Trim(),
                Line: int.Parse(m.Groups["line"].Value),
                Column: int.Parse(m.Groups["col"].Value),
                Severity: m.Groups["severity"].Value.ToLowerInvariant(),
                Code: m.Groups["code"].Value,
                Message: TokenOptimizer.Truncate(m.Groups["message"].Value.Trim(), 200)));
        }
        return items;
    }

    private static VerifyBuildResult Fail(string path, string message) =>
        new(Success: false, ErrorCount: 0, WarningCount: 0,
            ProjectPath: path, Errors: [], Warnings: [], Error: message);
}
