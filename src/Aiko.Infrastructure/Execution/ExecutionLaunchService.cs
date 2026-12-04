using System.Collections.Concurrent;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Domain.Execution;

namespace Aiko.Infrastructure.Execution;

/// <summary>
/// Turns a start request into the launch mode's behaviour: records the execution, then either leaves the
/// agent to the person, waits for their confirmation, or starts the chosen instance at once.
/// </summary>
public sealed class ExecutionLaunchService(
    IProjectCatalog projects,
    ICardStore cards,
    IProjectDefinitionStore definitions,
    IAppSettingsService settings,
    IAgentConfigService agents,
    IExecutionCoordinator executions,
    IAgentProcessRunner runner) : IExecutionLaunchService
{
    /// <summary>
    /// Executions a person paused or cancelled. Their runner may finish a moment later; that result must not
    /// flip a paused run back to running, so the monitor drops it.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> halted = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<StageExecution> StartAsync(
        CardReference card,
        string stageId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentAdapterId);

        var project = await projects.FindAsync(card.ProjectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {card.ProjectId}");
        var reference = new CardReference(project.Id, card.CardId);
        var sourceCard = await cards.FindAsync(reference, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown card: {project.Id}/{card.CardId}");

        // A start of a stage that is already being worked is the same run, not a second one: the live
        // process is the answer. Without this, a repeated request continues the execution with a new
        // attempt and then loses the process slot to the agent that is already working, which used to
        // report the live run as failed.
        var active = (await executions.ListAsync(reference, cancellationToken))
            .FirstOrDefault(candidate =>
                StringComparer.Ordinal.Equals(candidate.StageId, stageId) &&
                candidate.State is not (StageExecutionState.Completed or StageExecutionState.Cancelled) &&
                runner.IsRunning(candidate.Id));
        if (active is not null)
        {
            return active;
        }

        var mode = await ResolveModeAsync(
            project.Id,
            sourceCard.WorkflowId,
            stageId,
            cancellationToken);
        var agent = await ResolveAgentAsync(
            project.Id,
            agentAdapterId,
            agentInstanceId,
            cancellationToken);
        if (mode is not AgentLaunchMode.Manual && (agent is null || !agent.CanLaunchAcp))
        {
            throw new InvalidOperationException(
                $"Agent '{agentAdapterId}' cannot be started directly: choose an ACP instance with an " +
                "executable, or set the launch mode to manual.");
        }

        var adapterId = agent?.AdapterId ?? agent?.Id ?? agentAdapterId;
        var instanceId = agent?.Id ?? agentInstanceId;
        var execution = await executions.StartAsync(
            reference,
            stageId,
            adapterId,
            instanceId,
            cancellationToken);

        return mode switch
        {
            AgentLaunchMode.Automatic => await StartRunnerAsync(execution, agent!, cancellationToken),
            AgentLaunchMode.ManualConfirm => await executions.ReportAgentStateAsync(
                execution.Id,
                AgentAttemptState.WaitingForUser,
                $"Waiting for launch confirmation: {Display(agent)}.",
                cancellationToken),
            _ => execution
        };
    }

    /// <inheritdoc />
    public async ValueTask<StageExecution> LaunchAsync(
        string executionId,
        CancellationToken cancellationToken)
    {
        var execution = await executions.FindAsync(executionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown stage execution: {executionId}");
        if (execution.State is StageExecutionState.Completed or StageExecutionState.Cancelled)
        {
            throw new InvalidOperationException(
                $"Execution '{executionId}' is already {execution.State} and cannot be launched again.");
        }

        if (runner.IsRunning(executionId))
        {
            throw new InvalidOperationException(
                $"Execution '{executionId}' already has a running agent.");
        }

        var attempt = execution.CurrentAttempt
            ?? throw new InvalidOperationException(
                $"Execution '{executionId}' has no open attempt to launch.");
        var agent = await ResolveAgentAsync(
            execution.Card.ProjectId,
            attempt.AgentAdapterId,
            attempt.AgentInstanceId,
            cancellationToken);
        if (agent is null || !agent.CanLaunchAcp)
        {
            throw new InvalidOperationException(
                $"Agent '{attempt.AgentAdapterId}' cannot be started directly: choose an ACP instance with " +
                "an executable.");
        }

        if (execution.State is StageExecutionState.WaitingForUser or
            StageExecutionState.Paused or
            StageExecutionState.NeedsAttention)
        {
            execution = await executions.ResumeAsync(
                executionId,
                agent.AdapterId ?? agent.Id,
                agent.Id,
                cancellationToken);
        }

        return await StartRunnerAsync(execution, agent, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<StageExecution> ResumeAsync(
        string executionId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken)
    {
        var existing = await executions.FindAsync(executionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown stage execution: {executionId}");
        var agent = await ResolveAgentAsync(
            existing.Card.ProjectId,
            agentAdapterId,
            agentInstanceId,
            cancellationToken);
        var adapterId = agent?.AdapterId ?? agent?.Id ?? agentAdapterId;
        var resumed = await executions.ResumeAsync(
            executionId,
            adapterId,
            agent?.Id ?? agentInstanceId,
            cancellationToken);
        var sourceCard = await cards.FindAsync(resumed.Card, cancellationToken);
        var mode = sourceCard is null
            ? AgentLaunchMode.Manual
            : await ResolveModeAsync(
                resumed.Card.ProjectId,
                sourceCard.WorkflowId,
                resumed.StageId,
                cancellationToken);
        if (mode is not AgentLaunchMode.Manual && agent is not null && agent.CanLaunchAcp)
        {
            return await StartRunnerAsync(resumed, agent, cancellationToken);
        }

        return resumed;
    }

    /// <inheritdoc />
    public async ValueTask<StageExecution> PauseAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken)
    {
        halted[executionId] = 0;
        await runner.StopAsync(executionId, reason, cancellationToken);
        return await executions.PauseAsync(executionId, reason, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<StageExecution> CancelAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken)
    {
        halted[executionId] = 0;
        await runner.StopAsync(executionId, reason, cancellationToken);
        return await executions.ReportAgentStateAsync(
            executionId,
            AgentAttemptState.Cancelled,
            reason,
            cancellationToken);
    }

    private async ValueTask<StageExecution> StartRunnerAsync(
        StageExecution execution,
        EffectiveAgentConfig agent,
        CancellationToken cancellationToken,
        bool continuation = false)
    {
        halted.TryRemove(execution.Id, out _);
        var request = new AgentRunRequest(
            execution.Card.ProjectId,
            execution.Card,
            execution.StageId,
            execution.Id,
            agent,
            execution.WorkspacePath,
            BuildPrompt(execution, continuation));
        try
        {
            var handle = await runner.StartAsync(request, cancellationToken);
            _ = MonitorAsync(execution.Id, handle.Completion);
            return execution;
        }
        catch (Exception exception)
        {
            if (runner.IsRunning(execution.Id))
            {
                // Another start of the same run took the process slot between the check and this call:
                // the run is already being worked, and reporting a failure would park it for no reason.
                return execution;
            }

            return await executions.ReportAgentStateAsync(
                execution.Id,
                AgentAttemptState.Failed,
                exception.Message,
                cancellationToken);
        }
    }

    private async Task MonitorAsync(string executionId, Task<AgentRunResult> completion)
    {
        AgentRunResult result;
        try
        {
            result = await completion.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            result = new AgentRunResult(AgentAttemptState.Failed, null, exception.Message, null);
        }

        if (halted.TryRemove(executionId, out _))
        {
            // The person paused or cancelled while the process was ending; their decision is the answer.
            return;
        }

        try
        {
            var execution = await executions.FindAsync(executionId, CancellationToken.None);
            if (execution is null ||
                execution.State is StageExecutionState.Completed or StageExecutionState.Cancelled)
            {
                return;
            }

            if (result.State is AgentAttemptState.RateLimited)
            {
                await HandoffOnRateLimitAsync(execution, result, CancellationToken.None);
                return;
            }

            await executions.ReportAgentStateAsync(
                executionId,
                result.State,
                result.Message,
                CancellationToken.None);
        }
        catch
        {
            // The result is already in the log; a monitor that cannot write it must not take the daemon down.
        }
    }

    /// <summary>
    /// A rate-limited attempt is handed to the next allowed instance instead of parking the whole run:
    /// the card, its artifacts and its feed are the context the next agent continues from.
    /// </summary>
    private async Task HandoffOnRateLimitAsync(
        StageExecution execution,
        AgentRunResult result,
        CancellationToken cancellationToken)
    {
        var next = await ResolveNextAgentAsync(execution, cancellationToken);
        if (next is null)
        {
            await executions.ReportAgentStateAsync(
                execution.Id,
                AgentAttemptState.RateLimited,
                result.Message,
                cancellationToken);
            return;
        }

        try
        {
            var handedOff = await executions.HandoffAsync(
                execution.Id,
                next.AdapterId ?? next.Id,
                next.Id,
                cancellationToken);
            await StartRunnerAsync(handedOff, next, cancellationToken, continuation: true);
        }
        catch (Exception exception)
        {
            await executions.ReportAgentStateAsync(
                execution.Id,
                AgentAttemptState.Failed,
                exception.Message,
                cancellationToken);
        }
    }

    private async ValueTask<EffectiveAgentConfig?> ResolveNextAgentAsync(
        StageExecution execution,
        CancellationToken cancellationToken)
    {
        var sourceCard = await cards.FindAsync(execution.Card, cancellationToken);
        var stage = sourceCard is null
            ? null
            : await FindStageAsync(
                execution.Card.ProjectId,
                sourceCard.WorkflowId,
                execution.StageId,
                cancellationToken);
        // Instances of one adapter are different agents (different models or endpoints), so the chain is
        // judged by instance id; an old attempt that recorded only an adapter id still blocks that id.
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attempt in execution.Attempts)
        {
            attempted.Add(attempt.AgentInstanceId is { Length: > 0 } instance
                ? instance
                : attempt.AgentAdapterId);
        }

        var candidates = await agents.ListEffectiveAsync(execution.Card.ProjectId, cancellationToken);
        return candidates
            .Where(candidate => candidate.Enabled && candidate.CanLaunchAcp)
            .Where(candidate => stage?.Allows(candidate.AdapterId ?? candidate.Id) ?? true)
            .Where(candidate => !attempted.Contains(candidate.Id))
            .OrderByDescending(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private async ValueTask<Aiko.Domain.Workflow.StageDefinition?> FindStageAsync(
        string projectId,
        string workflowId,
        string stageId,
        CancellationToken cancellationToken)
    {
        var definition = await definitions.ReadAsync(projectId, cancellationToken);
        var workflow = definition.Workflows.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, workflowId));
        return workflow?.Stages.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, stageId));
    }

    private async ValueTask<AgentLaunchMode> ResolveModeAsync(
        string projectId,
        string workflowId,
        string stageId,
        CancellationToken cancellationToken)
    {
        var definition = await definitions.ReadAsync(projectId, cancellationToken);
        var workflow = definition.Workflows.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, workflowId));
        var stage = workflow?.Stages.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, stageId));
        if (stage?.AgentLaunchMode is { } stageMode)
        {
            return stageMode;
        }

        var effective = await settings.GetEffectiveLaunchAsync(projectId, cancellationToken);
        return effective.AgentLaunchMode;
    }

    private async ValueTask<EffectiveAgentConfig?> ResolveAgentAsync(
        string projectId,
        string agentAdapterId,
        string? agentInstanceId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(agentInstanceId))
        {
            return await agents.GetEffectiveAsync(projectId, agentInstanceId, cancellationToken);
        }

        var candidates = await agents.ListEffectiveAsync(projectId, cancellationToken);
        return candidates
            .Where(candidate =>
                StringComparer.OrdinalIgnoreCase.Equals(candidate.AdapterId, agentAdapterId) ||
                StringComparer.OrdinalIgnoreCase.Equals(candidate.Id, agentAdapterId))
            .OrderByDescending(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static string Display(EffectiveAgentConfig? agent) =>
        agent?.DisplayName is { Length: > 0 } name ? name : agent?.Id ?? "agent";

    private static string BuildPrompt(StageExecution execution, bool continuation = false)
    {
        var prompt =
            $"Aiko started execution {execution.Id} for card {execution.Card.CardId}, stage {execution.StageId}. " +
            "Do not call aiko_start_stage: this run is already open. Read the card and the project's stage " +
            "instruction (aiko_get_card, aiko_get_project_context), its artifacts and feed, do the stage's work, " +
            "report with aiko_report_progress, aiko_save_card_artifact, aiko_estimate_card and aiko_add_comment, " +
            $"and complete the stage with aiko_complete_stage executionId {execution.Id}. If Aiko says the run " +
            "waits for the user, stop and wait.";
        return continuation
            ? prompt + " The previous agent stopped at its rate limit; continue from the card's artifacts and " +
                "feed rather than starting the stage over."
            : prompt;
    }
}
