namespace Aiko.Application.Contracts;

/// <summary>
/// One line of an execution's agent log: what the agent printed, on which stream, and when.
/// </summary>
/// <param name="Id">Monotonic identifier within the installation; pages are read after it.</param>
/// <param name="ProjectId">Project the execution belongs to, by its immutable id.</param>
/// <param name="ExecutionId">Execution the line belongs to.</param>
/// <param name="Stream">Source of the line: <c>stdout</c>, <c>stderr</c> or <c>system</c>.</param>
/// <param name="Text">The line itself, truncated when it is longer than the log keeps.</param>
/// <param name="At">When the line was recorded.</param>
public sealed record ExecutionLogLine(
    long Id,
    string ProjectId,
    string ExecutionId,
    string Stream,
    string Text,
    DateTimeOffset At);
