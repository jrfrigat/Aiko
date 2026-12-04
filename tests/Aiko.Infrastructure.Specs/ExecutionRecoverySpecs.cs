using Aiko.Domain.Execution;
using Aiko.Infrastructure.Execution;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// After a daemon restart, a run the journal still calls running has no process behind it; recovery parks
/// it where a person can resume it.
/// </summary>
public sealed class ExecutionRecoverySpecs
{
    [Fact]
    public async Task Running_executions_become_needing_attention_after_a_restart()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var card = InfrastructureSpecs.CreateCard(
                context.Project.Id,
                $"TASK-RECOVERY-{Guid.NewGuid():N}"[..22],
                1);
            await context.Cards.SaveAsync(card, 0, CancellationToken.None);
            var execution = await context.Executions.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                CancellationToken.None);
            Assert.Equal(StageExecutionState.Running, execution.State);

            var recovery = new ExecutionRecoveryService(context.Executions);
            await recovery.RecoverAsync(CancellationToken.None);

            var recovered = await context.Executions.FindAsync(execution.Id, CancellationToken.None);
            Assert.Equal(StageExecutionState.NeedsAttention, recovered!.State);
            Assert.Contains(recovered.Attempts, attempt => attempt.State is AgentAttemptState.Failed);

            // A second pass finds nothing running and changes nothing.
            await recovery.RecoverAsync(CancellationToken.None);
            Assert.Equal(
                StageExecutionState.NeedsAttention,
                (await context.Executions.FindAsync(execution.Id, CancellationToken.None))!.State);
        });
    }
}
