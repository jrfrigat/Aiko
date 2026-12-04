using Aiko.Infrastructure.Execution;

namespace Aiko.Server;

/// <summary>
/// Runs the execution recovery once, before the daemon starts answering: a run the journal still calls
/// running has no process behind it after a restart.
/// </summary>
internal sealed class ExecutionRecoveryHostedService(ExecutionRecoveryService recovery) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await recovery.RecoverAsync(cancellationToken);
        }
        catch
        {
            // A recovery that cannot run must not keep the daemon from serving; the run stays as it was.
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
