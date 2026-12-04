namespace Aiko.Application.Contracts;

/// <summary>
/// The agent output of a stage execution, page by page. The store is append-only: a line that was written
/// stays in the same order for every reader, and a reader that lost its stream catches up by asking for what
/// came after the last id it saw.
/// </summary>
public interface IExecutionLogStore
{
    /// <summary>
    /// Records one line of agent output and publishes it for live subscribers.
    /// </summary>
    /// <param name="projectId">Project the execution belongs to, by id or handle.</param>
    /// <param name="executionId">Execution the line belongs to.</param>
    /// <param name="stream">Source of the line, for example <c>stdout</c> or <c>stderr</c>.</param>
    /// <param name="text">The line; it is truncated when longer than the store keeps.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<ExecutionLogLine> AppendAsync(
        string projectId,
        string executionId,
        string stream,
        string text,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads the lines recorded after <paramref name="afterId"/>, oldest first.
    /// </summary>
    /// <param name="projectId">Project the execution belongs to, by id or handle.</param>
    /// <param name="executionId">Execution to read.</param>
    /// <param name="afterId">Last id the caller has seen, or zero to start at the beginning.</param>
    /// <param name="limit">Maximum number of lines to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<ExecutionLogLine>> ReadAsync(
        string projectId,
        string executionId,
        long afterId,
        int limit,
        CancellationToken cancellationToken);
}
