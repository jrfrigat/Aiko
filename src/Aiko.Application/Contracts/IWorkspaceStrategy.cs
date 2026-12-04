using Aiko.Domain.Execution;

namespace Aiko.Application.Contracts;

/// <summary>
/// Prepares the directory a stage execution works in: the project's shared checkout, or a checkout of its
/// own when the project runs in worktree mode.
/// </summary>
public interface IWorkspaceStrategy
{
    /// <summary>
    /// Prepares the workspace of one execution. A worktree belongs to the execution, so a retry of the same
    /// execution finds the same path rather than a second checkout.
    /// </summary>
    /// <param name="projectId">Project the execution belongs to.</param>
    /// <param name="projectRoot">Root of the project's checkout.</param>
    /// <param name="executionId">Execution the workspace belongs to.</param>
    /// <param name="mode">Mode the project's settings put in force.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<WorkspacePreparation> PrepareAsync(
        string projectId,
        string projectRoot,
        string executionId,
        WorkspaceMode mode,
        CancellationToken cancellationToken);
}

/// <summary>The directory and mode a run actually got.</summary>
/// <param name="Path">Full path of the checkout.</param>
/// <param name="Mode">Mode the checkout represents.</param>
public sealed record WorkspacePreparation(string Path, WorkspaceMode Mode);
