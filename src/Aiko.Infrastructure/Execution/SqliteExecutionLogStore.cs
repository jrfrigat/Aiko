using System.Text.Json;
using Aiko.Application.Contracts;
using Aiko.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace Aiko.Infrastructure.Execution;

/// <summary>
/// SQLite-backed agent log of a stage execution: append-only lines, read page by page by their id.
/// </summary>
/// <remarks>
/// The log is telemetry rather than a project document: it is bounded per execution and a rebuild of the
/// database may lose it, while the card's history, artifacts and feed stay in their own stores. The event
/// journal carries each line too, so a client that reconnects with a Last-Event-Id replays the same sequence
/// the log endpoint pages through.
/// </remarks>
public sealed class SqliteExecutionLogStore(
    AikoDatabase database,
    IProjectCatalog projects,
    IAikoEventPublisher? events = null) : IExecutionLogStore
{
    private const string TruncationMarker = "…[truncated]";

    /// <summary>Longest text one line keeps; the seam lets a spec use a small value.</summary>
    internal int MaximumTextLength { get; init; } = 4_000;

    /// <summary>How many lines one execution keeps; older lines are dropped on append.</summary>
    internal int MaximumLines { get; init; } = 20_000;

    /// <inheritdoc />
    public async ValueTask<ExecutionLogLine> AppendAsync(
        string projectId,
        string executionId,
        string stream,
        string text,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        var project = await projects.FindAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {projectId}");
        var normalizedStream = string.IsNullOrWhiteSpace(stream) ? "system" : stream.Trim();
        var normalizedText = Truncate(text);
        var at = DateTimeOffset.UtcNow;

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                INSERT INTO execution_logs(project_id, execution_id, stream, text, created_utc)
                VALUES ($projectId, $executionId, $stream, $text, $createdUtc)
                RETURNING id;
                """;
            command.Parameters.AddWithValue("$projectId", project.Id);
            command.Parameters.AddWithValue("$executionId", executionId);
            command.Parameters.AddWithValue("$stream", normalizedStream);
            command.Parameters.AddWithValue("$text", normalizedText);
            command.Parameters.AddWithValue("$createdUtc", at.ToString("O"));
            var id = (long)(await command.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("The log insert returned no id."));

            await TrimAsync(connection, executionId, cancellationToken);

            var line = new ExecutionLogLine(id, project.Id, executionId, normalizedStream, normalizedText, at);
            if (events is not null)
            {
                await events.PublishAsync(
                    project.Id,
                    AikoEventTypes.ExecutionLog,
                    JsonSerializer.Serialize(line, ExecutionLogJsonContext.Default.ExecutionLogLine),
                    cancellationToken);
            }

            return line;
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ExecutionLogLine>> ReadAsync(
        string projectId,
        string executionId,
        long afterId,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        var project = await projects.FindAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {projectId}");
        var normalizedLimit = Math.Clamp(limit, 1, 500);

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, project_id, execution_id, stream, text, created_utc
            FROM execution_logs
            WHERE project_id = $projectId
              AND execution_id = $executionId
              AND id > $afterId
            ORDER BY id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$projectId", project.Id);
        command.Parameters.AddWithValue("$executionId", executionId);
        command.Parameters.AddWithValue("$afterId", afterId);
        command.Parameters.AddWithValue("$limit", normalizedLimit);

        var lines = new List<ExecutionLogLine>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(new ExecutionLogLine(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture)));
        }

        return lines;
    }

    private string Truncate(string? text)
    {
        var value = text ?? string.Empty;
        if (value.Length <= MaximumTextLength)
        {
            return value;
        }

        if (MaximumTextLength <= TruncationMarker.Length)
        {
            return value[..Math.Max(0, MaximumTextLength)];
        }

        return value[..(MaximumTextLength - TruncationMarker.Length)] + TruncationMarker;
    }

    /// <summary>
    /// Drops the lines older than the last <see cref="MaximumLines"/> of this execution. The subquery finds
    /// the boundary; when the execution has fewer lines it returns null and nothing is deleted.
    /// </summary>
    private async ValueTask TrimAsync(
        SqliteConnection connection,
        string executionId,
        CancellationToken cancellationToken)
    {
        if (MaximumLines <= 0)
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            DELETE FROM execution_logs
            WHERE execution_id = $executionId
              AND id <= (
                  SELECT id
                  FROM execution_logs
                  WHERE execution_id = $executionId
                  ORDER BY id DESC
                  LIMIT 1 OFFSET $maximumLines);
            """;
        command.Parameters.AddWithValue("$executionId", executionId);
        command.Parameters.AddWithValue("$maximumLines", MaximumLines);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
