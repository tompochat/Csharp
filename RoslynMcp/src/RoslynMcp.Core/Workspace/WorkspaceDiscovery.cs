using System.IO;

namespace RoslynMcp.Core.Workspace;

/// <summary>
/// Scans upward from a file path to locate the nearest .csproj or .sln file.
/// </summary>
public static class WorkspaceDiscovery
{
    /// <summary>
    /// Returns the nearest .csproj file at or above <paramref name="filePath"/>'s directory,
    /// or null if none found.
    /// </summary>
    public static string? FindProjectFile(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (dir is not null)
        {
            var csproj = Directory.GetFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly)
                                  .FirstOrDefault();
            if (csproj is not null)
                return csproj;

            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    /// <summary>
    /// Returns the nearest .sln file at or above <paramref name="filePath"/>'s directory,
    /// or null if none found.
    /// </summary>
    public static string? FindSolutionFile(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (dir is not null)
        {
            var sln = Directory.GetFiles(dir, "*.sln", SearchOption.TopDirectoryOnly)
                               .FirstOrDefault();
            if (sln is not null)
                return sln;

            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    /// <summary>
    /// Returns the nearest .csproj path, falling back to .sln, falling back to null.
    /// </summary>
    public static string? FindNearestProjectOrSolution(string filePath) =>
        FindProjectFile(filePath) ?? FindSolutionFile(filePath);

    /// <summary>
    /// Ensures <paramref name="filePath"/> exists and is a .cs file.
    /// Throws <see cref="FileNotFoundException"/> or <see cref="ArgumentException"/> otherwise.
    /// </summary>
    public static string ValidateCsFile(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        if (!File.Exists(full))
            throw new FileNotFoundException($"File not found: {full}", full);
        if (!full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Expected a .cs file, got: {full}");
        return full;
    }
}
