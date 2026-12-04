using Aiko.Domain.Cards;
using Aiko.Domain.Execution;

namespace Aiko.Application.Agents;

/// <summary>
/// Starts the agent of a stage execution and reports what became of the turn.
/// </summary>
/// <remarks>
/// The runner owns the process, not the execution: it starts the configured agent in the execution's
/// workspace, streams its output into the execution log and returns the classified outcome. Turning that
/// outcome into an attempt state, a handoff or a completed stage belongs to the launch service, so a process
/// failure cannot silently close a stage.
/// </remarks>
public interface IAgentProcessRunner
{
    /// <summary>
    /// Starts the agent for one execution. The returned handle completes when the turn is over; a second
    /// start of an execution that is still running is refused.
    /// </summary>
    ValueTask<AgentRunHandle> StartAsync(
        AgentRunRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Asks the running agent of an execution to stop. A call for an execution with no process is ignored,
    /// so stopping twice is harmless.
    /// </summary>
    ValueTask StopAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>Whether Aiko currently runs a process for the execution.</summary>
    bool IsRunning(string executionId);
}

/// <summary>Everything the runner needs to start one agent turn.</summary>
/// <param name="ProjectId">Project the execution belongs to, by id or handle.</param>
/// <param name="Card">Card being worked.</param>
/// <param name="StageId">Stage being worked.</param>
/// <param name="ExecutionId">Execution the turn belongs to.</param>
/// <param name="Agent">Effective configuration of the agent instance, including its ACP environment.</param>
/// <param name="WorkspaceRoot">Directory the agent works in; file access stays inside it.</param>
/// <param name="Prompt">The stage prompt handed to the agent.</param>
public sealed record AgentRunRequest(
    string ProjectId,
    CardReference Card,
    string StageId,
    string ExecutionId,
    EffectiveAgentConfig Agent,
    string WorkspaceRoot,
    string Prompt);

/// <summary>A started turn: its completion is the classified result.</summary>
/// <param name="ExecutionId">Execution the turn belongs to.</param>
/// <param name="Completion">Completes when the agent's turn is over.</param>
public sealed record AgentRunHandle(string ExecutionId, Task<AgentRunResult> Completion);

/// <summary>What one agent turn produced.</summary>
/// <param name="State">Classified outcome: completed, rate-limited, failed or cancelled.</param>
/// <param name="ExitCode">Process exit code, or null when the transport has none.</param>
/// <param name="Message">The last useful output or the failure's own words.</param>
/// <param name="SessionId">Transport session, when one was opened.</param>
public sealed record AgentRunResult(
    AgentAttemptState State,
    int? ExitCode,
    string? Message,
    string? SessionId);
