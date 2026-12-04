using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Domain.Execution;
using Aiko.Infrastructure.Agents;
using Aiko.Infrastructure.Execution;
using Capastrum.Acp;
using Capastrum.Acp.Protocol;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// The ACP process runner: it starts the configured instance, streams its output into the execution log
/// and reports the classified outcome.
/// </summary>
public sealed class AcpAgentProcessRunnerSpecs
{
    [Fact]
    public async Task A_turn_streams_text_into_the_log_and_reports_completed()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var factory = new FakeAcpClientFactory();
            factory.Session.OnPrompt = (_, _) =>
            {
                factory.Session.Options!.OnText("hello from the agent");
                return ValueTask.FromResult(
                    new AcpPromptResponse { StopReason = AcpStopReason.EndTurn });
            };
            var environment = new Dictionary<string, string>
            {
                ["ANTHROPIC_BASE_URL"] = "https://api.deepseek.com/anthropic",
                ["ANTHROPIC_MODEL"] = "deepseek-flash[1m]"
            };
            var runner = CreateRunner(context, factory, out var endpoints);
            var request = CreateRequest(context, environment);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AgentAttemptState.Completed, result.State);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("hello from the agent", result.Message);
            Assert.NotNull(factory.Options);
            Assert.Equal("node", factory.Options!.Executable);
            Assert.Equal(environment, factory.Options.Environment);
            Assert.Equal(Path.GetFullPath(context.Project.RootPath), factory.Options.WorkspaceRoot);
            Assert.Equal("scoped-token", Assert.Single(endpoints.Revoked).AccessToken);

            // The text reached the execution log, not just the in-memory callback.
            var lines = await new SqliteExecutionLogStore(context.Database, context.Catalog)
                .ReadAsync(context.Project.Id, request.ExecutionId, 0, 10, CancellationToken.None);
            var line = Assert.Single(lines);
            Assert.Equal("hello from the agent", line.Text);
            Assert.Equal("stdout", line.Stream);

            // The session was opened with the project MCP endpoint and closed when the turn ended.
            var server = Assert.Single(factory.Session.McpServers!);
            Assert.Equal(endpoints.Endpoint.Url, server.Url);
            Assert.True(factory.Session.Closed);
            Assert.False(runner.IsRunning(request.ExecutionId));
        });
    }

    [Fact]
    public async Task A_rate_limited_turn_is_classified_as_rate_limited()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var factory = new FakeAcpClientFactory();
            factory.Session.OnPrompt = (_, _) =>
            {
                factory.Session.Options!.OnText("usage limit reached");
                return ValueTask.FromResult(
                    new AcpPromptResponse { StopReason = AcpStopReason.Refusal });
            };
            var runner = CreateRunner(context, factory, out _);
            var request = CreateRequest(context, environment: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AgentAttemptState.RateLimited, result.State);
            Assert.Equal(1, result.ExitCode);
        });
    }

    [Fact]
    public async Task Stopping_a_run_cancels_it_and_ends_the_session()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var factory = new FakeAcpClientFactory();
            factory.Session.OnPrompt = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new AcpPromptResponse { StopReason = AcpStopReason.Cancelled };
            };
            var runner = CreateRunner(context, factory, out _);
            var request = CreateRequest(context, environment: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            await WaitUntilAsync(() => runner.IsRunning(request.ExecutionId));
            await runner.StopAsync(request.ExecutionId, "stop", CancellationToken.None);
            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(AgentAttemptState.Cancelled, result.State);
            Assert.True(factory.Session.Closed);
            await WaitUntilAsync(() => !runner.IsRunning(request.ExecutionId));
        });
    }

    [Fact]
    public async Task A_second_start_of_the_same_execution_is_refused()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var factory = new FakeAcpClientFactory();
            factory.Session.OnPrompt = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new AcpPromptResponse { StopReason = AcpStopReason.Cancelled };
            };
            var runner = CreateRunner(context, factory, out _);
            var request = CreateRequest(context, environment: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            await WaitUntilAsync(() => runner.IsRunning(request.ExecutionId));
            var refusal = Assert.Throws<InvalidOperationException>(
                () => runner.StartAsync(request, CancellationToken.None));
            Assert.Contains("already has a running agent", refusal.Message, StringComparison.Ordinal);

            await runner.StopAsync(request.ExecutionId, "stop", CancellationToken.None);
            await handle.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        });
    }

    private static AcpAgentProcessRunner CreateRunner(
        TestContext context,
        FakeAcpClientFactory factory,
        out FakeMcpEndpoint endpoints)
    {
        endpoints = new FakeMcpEndpoint();
        return new AcpAgentProcessRunner(
            factory,
            endpoints,
            new SqliteExecutionLogStore(context.Database, context.Catalog),
            context.Catalog,
            [new ClaudeCodeAgentAdapter()],
            new AgentLaunchRegistry());
    }

    private static AgentRunRequest CreateRequest(
        TestContext context,
        IReadOnlyDictionary<string, string>? environment) =>
        new(
            context.Project.Id,
            new CardReference(context.Project.Id, "TASK-RUNNER"),
            "implementation",
            Guid.NewGuid().ToString("N"),
            new EffectiveAgentConfig(
                Id: "claude-deepseek",
                Enabled: true,
                Transport: AgentTransport.Acp,
                Fallback: AgentTransport.Command,
                Priority: 0,
                Capabilities: AgentCapabilityProfile.Default,
                Acp: new AgentAcpConfig(
                    Executable: "node",
                    Args: ["agent.js"],
                    Environment: environment),
                Sdk: null,
                CommandClaim: true,
                SupportedTransports: [AgentTransport.Command, AgentTransport.Acp],
                Sources: new Dictionary<string, AgentConfigSource>(),
                AdapterId: "claude-code",
                DisplayName: "Claude deepseek"),
            context.Project.RootPath,
            "Do the stage.");

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The condition did not become true in time.");
    }

    private sealed class FakeAcpClientFactory : IAcpClientFactory
    {
        public FakeSession Session { get; } = new();

        public AcpLaunchOptions? Options { get; private set; }

        public Task<IAcpClientSession> StartAsync(
            AcpLaunchOptions options,
            CancellationToken cancellationToken)
        {
            Options = options;
            Session.Options = options;
            return Task.FromResult<IAcpClientSession>(Session);
        }
    }

    private sealed class FakeSession : IAcpClientSession
    {
        public AcpLaunchOptions? Options { get; set; }

        public IReadOnlyList<AcpMcpServer>? McpServers { get; private set; }

        public bool Closed { get; private set; }

        public Func<string, CancellationToken, ValueTask<AcpPromptResponse>>? OnPrompt { get; set; }

        public ValueTask<string> NewSessionAsync(
            IReadOnlyList<AcpMcpServer> mcpServers,
            CancellationToken cancellationToken)
        {
            McpServers = mcpServers;
            return ValueTask.FromResult("session-1");
        }

        public ValueTask<AcpPromptResponse> SendPromptAsync(
            string sessionId,
            string prompt,
            CancellationToken cancellationToken) =>
            OnPrompt is null
                ? ValueTask.FromResult(new AcpPromptResponse { StopReason = AcpStopReason.EndTurn })
                : OnPrompt(prompt, cancellationToken);

        public ValueTask CloseSessionAsync(string sessionId, CancellationToken cancellationToken)
        {
            Closed = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeMcpEndpoint : IAgentMcpEndpoint
    {
        public AgentMcpEndpoint Endpoint { get; } =
            new("http://127.0.0.1:1/mcp/projects/test", "scoped-token");

        public List<AgentMcpEndpoint> Revoked { get; } = [];

        public ValueTask<AgentMcpEndpoint> GetAsync(
            string projectId,
            string deliveryId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(Endpoint);

        public ValueTask RevokeAsync(
            AgentMcpEndpoint endpoint,
            CancellationToken cancellationToken)
        {
            Revoked.Add(endpoint);
            return ValueTask.CompletedTask;
        }
    }
}
