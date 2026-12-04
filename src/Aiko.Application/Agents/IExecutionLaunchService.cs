using Aiko.Domain.Cards;
using Aiko.Domain.Execution;

namespace Aiko.Application.Agents;

/// <summary>
/// Starts and steers a stage execution's agent according to the launch mode in force.
/// </summary>
/// <remarks>
/// The launch mode decides what happens after the execution is recorded: <c>Manual</c> leaves the agent to
/// the person, <c>ManualConfirm</c> waits for the explicit launch, and <c>Automatic</c> starts the chosen
/// instance at once. The service owns that decision; the coordinator stays the authority on whether an
/// execution may exist at all.
/// </remarks>
public interface IExecutionLaunchService
{
    /// <summary>
    /// Records a stage execution and starts its agent when the mode says so.
    /// </summary>
    ValueTask<StageExecution> StartAsync(
        CardReference card,
        string stageId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Launches the agent of an existing execution, for example after a manual confirmation.
    /// </summary>
    ValueTask<StageExecution> LaunchAsync(
        string executionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Resumes a paused or waiting execution; the agent starts again when the mode is not manual.
    /// </summary>
    ValueTask<StageExecution> ResumeAsync(
        string executionId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken);

    /// <summary>Stops the agent's process, then pauses the execution.</summary>
    ValueTask<StageExecution> PauseAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>Stops the agent's process, then cancels the execution.</summary>
    ValueTask<StageExecution> CancelAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken);
}
