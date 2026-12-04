using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Aiko.Infrastructure.Storage;

namespace Aiko.Infrastructure.Execution;

/// <summary>
/// The workspace of a run: the shared checkout, or a detached git worktree of its own under the daemon's
/// data directory.
/// </summary>
/// <remarks>
/// A worktree is created from the project's HEAD and is left in place when the run ends: the changes in it
/// are the work, and removing the checkout would remove what the person came to collect. The execution
/// carries its path, so a handoff and the screen both name the same directory.
/// </remarks>
public sealed class WorkspaceStrategy(IGitClient git, AikoDataPaths dataPaths) : IWorkspaceStrategy
{
    /// <inheritdoc />
    public async ValueTask<WorkspacePreparation> PrepareAsync(
        string projectId,
        string projectRoot,
        string executionId,
        WorkspaceMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);

        if (mode is WorkspaceMode.Shared)
        {
            return new WorkspacePreparation(projectRoot, WorkspaceMode.Shared);
        }

        var path = dataPaths.WorktreeDirectory(projectId, executionId);
        var failure = await git.AddWorktreeAsync(projectRoot, path, cancellationToken);
        if (failure is not null)
        {
            throw new InvalidOperationException(
                $"Cannot create the run's worktree at '{path}': {failure}");
        }

        return new WorkspacePreparation(path, WorkspaceMode.Worktree);
    }
}
