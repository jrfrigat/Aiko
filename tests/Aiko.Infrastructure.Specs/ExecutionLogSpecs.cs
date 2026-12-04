using Aiko.Application.Contracts;
using Aiko.Infrastructure.Execution;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// The execution log: append-only lines, read by id, bounded per execution.
/// </summary>
public sealed class ExecutionLogSpecs
{
    [Fact]
    public async Task Lines_are_appended_and_read_in_pages()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var store = new SqliteExecutionLogStore(context.Database, context.Catalog);
            var first = await store.AppendAsync(
                context.Project.Id, "execution-1", "stdout", "one", CancellationToken.None);
            var second = await store.AppendAsync(
                context.Project.Id, "execution-1", "stderr", "two", CancellationToken.None);
            var third = await store.AppendAsync(
                context.Project.Id, "execution-1", "system", "three", CancellationToken.None);

            // Ids are the page cursor: the order the agent wrote is the order every reader sees.
            Assert.True(first.Id < second.Id);
            Assert.True(second.Id < third.Id);

            var page = await store.ReadAsync(
                context.Project.Id, "execution-1", 0, 2, CancellationToken.None);
            Assert.Equal(["one", "two"], page.Select(line => line.Text));
            Assert.Equal(["stdout", "stderr"], page.Select(line => line.Stream));

            var rest = await store.ReadAsync(
                context.Project.Id, "execution-1", second.Id, 10, CancellationToken.None);
            var last = Assert.Single(rest);
            Assert.Equal("three", last.Text);
            Assert.Equal("system", last.Stream);
        });
    }

    [Fact]
    public async Task A_long_line_is_truncated_and_published_as_an_event()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var publisher = new RecordingPublisher();
            var store = new SqliteExecutionLogStore(context.Database, context.Catalog, publisher)
            {
                MaximumTextLength = 20
            };

            var line = await store.AppendAsync(
                context.Project.Id, "execution-2", "stdout", new string('x', 100), CancellationToken.None);

            Assert.Equal(20, line.Text.Length);
            Assert.EndsWith("…[truncated]", line.Text, StringComparison.Ordinal);

            var published = Assert.Single(publisher.Published);
            Assert.Equal(AikoEventTypes.ExecutionLog, published.Type);
            Assert.Contains("execution-2", published.Payload, StringComparison.Ordinal);
            Assert.Contains("stdout", published.Payload, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Rotation_keeps_only_the_last_lines_of_an_execution()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var store = new SqliteExecutionLogStore(context.Database, context.Catalog)
            {
                MaximumLines = 5
            };

            for (var index = 0; index < 7; index++)
            {
                await store.AppendAsync(
                    context.Project.Id,
                    "execution-3",
                    "stdout",
                    $"line-{index}",
                    CancellationToken.None);
            }

            var lines = await store.ReadAsync(
                context.Project.Id, "execution-3", 0, 100, CancellationToken.None);
            Assert.Equal(
                ["line-2", "line-3", "line-4", "line-5", "line-6"],
                lines.Select(line => line.Text));
        });
    }

    private sealed class RecordingPublisher : IAikoEventPublisher
    {
        public List<(string ProjectId, string Type, string Payload)> Published { get; } = [];

        public ValueTask<AikoEvent> PublishAsync(
            string projectId,
            string type,
            string payloadJson,
            CancellationToken cancellationToken)
        {
            Published.Add((projectId, type, payloadJson));
            return ValueTask.FromResult(
                new AikoEvent(Published.Count, projectId, type, DateTimeOffset.UtcNow, payloadJson));
        }
    }
}
