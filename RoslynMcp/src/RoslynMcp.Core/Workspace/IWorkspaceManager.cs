using Microsoft.CodeAnalysis;

namespace RoslynMcp.Core.Workspace;

public interface IWorkspaceManager
{
    Task<(Solution Solution, long LoadMs)> GetOrLoadSolutionAsync(
        string projectOrSolutionPath,
        CancellationToken ct = default);
}
