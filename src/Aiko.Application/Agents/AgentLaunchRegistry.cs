using System.Collections.Concurrent;

namespace Aiko.Application.Agents;

/// <summary>
/// The processes Aiko currently runs, one per stage execution. It is what keeps a second launch from
/// starting beside the first and what a stop asks to end.
/// </summary>
/// <remarks>
/// The registry is in-process on purpose: a process handle cannot be shared across daemon instances, and
/// the execution journal already says which runs were left running by a previous daemon. Recovery marks
/// those as needing attention instead of pretending their process is still reachable.
/// </remarks>
public sealed class AgentLaunchRegistry
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> launches =
        new(StringComparer.Ordinal);

    /// <summary>Whether a process is registered for the execution.</summary>
    public bool IsRunning(string executionId) =>
        launches.ContainsKey(executionId);

    /// <summary>
    /// Registers a launch for the execution and returns its cancellation source. Returns false when the
    /// execution already has a process, so the caller can refuse a second one.
    /// </summary>
    public bool TryBegin(string executionId, out CancellationTokenSource cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        var source = new CancellationTokenSource();
        if (launches.TryAdd(executionId, source))
        {
            cancellation = source;
            return true;
        }

        source.Dispose();
        cancellation = null!;
        return false;
    }

    /// <summary>Removes a finished launch; the cancellation source is disposed.</summary>
    public void End(string executionId)
    {
        if (launches.TryRemove(executionId, out var source))
        {
            source.Dispose();
        }
    }

    /// <summary>Asks the running process of the execution to stop; a missing launch is ignored.</summary>
    public void Cancel(string executionId)
    {
        if (launches.TryGetValue(executionId, out var source))
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The run ended between the lookup and the cancel; there is nothing left to stop.
            }
        }
    }
}
