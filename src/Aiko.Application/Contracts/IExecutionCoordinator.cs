using Aiko.Domain.Cards;
using Aiko.Domain.Execution;

namespace Aiko.Application.Contracts;

/// <summary>
/// Coordinator of stage executions: the StageExecution life cycle,
/// agent attempts, progress, scope expansion and handoffs.
/// </summary>
public interface IExecutionCoordinator
{
    /// <summary>
    /// Returns all stage executions of the card in creation order.
    /// </summary>
    ValueTask<IReadOnlyList<StageExecution>> ListAsync(
        CardReference card,
        CancellationToken cancellationToken);

    /// <summary>
    /// Finds an execution by identifier or returns null.
    /// </summary>
    ValueTask<StageExecution?> FindAsync(
        string executionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Where each stage of each card got to: the latest run per (card, stage) pair, for the screens that show a
    /// card's progress without loading its whole history.
    /// </summary>
    /// <param name="projectId">Project to read, by id or by its readable handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<StageRunSummary>> ReadStageRunsAsync(
        string projectId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The stage executions running right now, with the scope their cards declared.
    /// </summary>
    /// <remarks>
    /// The same facts the start gate weighs when it refuses an overlapping start, so a caller can tell what
    /// may run beside what without re-deriving the overlap rule.
    /// </remarks>
    /// <param name="projectId">Project to read, by id or by its readable handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<RunningScope>> ReadRunningScopesAsync(
        string projectId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Starts a new stage execution of the card for the given agent;
    /// parallel active executions of one card are rejected.
    /// </summary>
    ValueTask<StageExecution> StartAsync(
        CardReference card,
        string stageId,
        string agentAdapterId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Starts a new stage execution and records the configured agent instance it runs as.
    /// </summary>
    /// <param name="card">Card being worked.</param>
    /// <param name="stageId">Stage to run.</param>
    /// <param name="agentAdapterId">Agent adapter that takes the stage.</param>
    /// <param name="agentInstanceId">Configured agent instance, when the caller knows it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<StageExecution> StartAsync(
        CardReference card,
        string stageId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Hands the execution to another agent: writes a handoff document,
    /// closes the current attempt and opens a new one.
    /// </summary>
    ValueTask<StageExecution> HandoffAsync(
        string executionId,
        string targetAgentAdapterId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Hands the execution to a configured instance of another agent, so the next attempt keeps the
    /// environment that instance carries.
    /// </summary>
    ValueTask<StageExecution> HandoffAsync(
        string executionId,
        string targetAgentAdapterId,
        string? targetAgentInstanceId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Every execution currently in the running state, across all projects or one of them. Used after a
    /// daemon restart, when no process survives but the journal still says the run is going.
    /// </summary>
    ValueTask<IReadOnlyList<StageExecution>> ListRunningAsync(
        string? projectId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Records progress: summary, completed and remaining steps,
    /// and the full list of changed files.
    /// </summary>
    ValueTask<StageExecution> ReportProgressAsync(
        string executionId,
        string summary,
        IReadOnlyList<string> completedSteps,
        IReadOnlyList<string> remainingSteps,
        IReadOnlyList<string> actualChangedFiles,
        CancellationToken cancellationToken);

    /// <summary>Requests a declared-scope expansion; what happens next is the project's own
    /// <c>scopeExpansionPolicy</c> - the run waits for the user, the files join the card's declared scope and
    /// the run keeps going, or the request is refused.</summary>
    ValueTask<StageExecution> RequestScopeExpansionAsync(
        string executionId,
        IReadOnlyList<string> requestedScopeFiles,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>Completes the execution: records the actual files and artifacts, updates the card and closes
    /// the attempt.</summary>
    ValueTask<StageExecution> CompleteAsync(
        string executionId,
        IReadOnlyList<string> actualChangedFiles,
        IReadOnlyList<string> artifacts,
        CancellationToken cancellationToken);

    /// <summary>Pauses the execution, preserving its workspace and history.</summary>
    ValueTask<StageExecution> PauseAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>Resumes a paused or waiting execution with a new agent attempt.</summary>
    ValueTask<StageExecution> ResumeAsync(
        string executionId,
        string agentAdapterId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Resumes a paused or waiting execution with a new attempt of the given configured instance, so a
    /// relaunched agent keeps the environment the instance carries.
    /// </summary>
    ValueTask<StageExecution> ResumeAsync(
        string executionId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken);

    /// <summary>Reports the state of the current agent attempt (rate-limited included) and synchronizes the
    /// execution state with it.</summary>
    ValueTask<StageExecution> ReportAgentStateAsync(
        string executionId,
        AgentAttemptState state,
        string? exitReason,
        CancellationToken cancellationToken);

    /// <summary>Reports a Git commit for the execution, honouring the project's commit policy: allow records
    /// it, ask records a pending request, deny rejects it.</summary>
    ValueTask<StageExecution> ReportCommitAsync(
        string executionId,
        string? commitSha,
        string message,
        IReadOnlyList<string> files,
        CancellationToken cancellationToken);

    /// <summary>Approves or rejects the pending commit request of the execution and resumes it.</summary>
    ValueTask<StageExecution> ApproveCommitAsync(
        string executionId,
        bool approved,
        CancellationToken cancellationToken);
}
