using Aiko.Application.Contracts;
using Aiko.Domain.Execution;

namespace Aiko.Infrastructure.Execution;

/// <summary>
/// What a daemon restart leaves behind: executions whose journal still says they are running, while the
/// process that ran them is gone. They are moved to needs-attention so a person can resume them, instead of
/// showing a run that no longer exists as live work.
/// </summary>
public sealed class ExecutionRecoveryService(IExecutionCoordinator executions)
{
    /// <summary>Marks every running execution as needing attention. Idempotent: a second pass finds none.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        var running = await executions.ListRunningAsync(projectId: null, cancellationToken);
        foreach (var execution in running)
        {
            await executions.ReportAgentStateAsync(
                execution.Id,
                AgentAttemptState.Failed,
                "Aiko restarted while the agent was running. Resume the run to launch it again.",
                cancellationToken);
        }
    }
}
