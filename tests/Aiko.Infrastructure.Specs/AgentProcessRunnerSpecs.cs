using System.Text.Json;
using System.Threading.Channels;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Domain.Execution;
using Aiko.Infrastructure.Agents;
using Aiko.Infrastructure.Execution;
using Capastrum.Acp;
using Capastrum.Acp.ClaudeCode;
using Capastrum.Acp.Protocol;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// The agent process runner: it starts the configured instance, streams its output into the execution log
/// and reports the classified outcome, over ACP or through the native Claude Code action.
/// </summary>
public sealed class AgentProcessRunnerSpecs
{
    [Fact]
    public async Task An_acp_turn_streams_text_into_the_log_and_reports_completed()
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
    public async Task An_acp_rate_limited_turn_is_classified_as_rate_limited()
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
    public async Task Stopping_an_acp_run_cancels_it_and_ends_the_session()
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

    [Fact]
    public async Task A_native_turn_runs_without_an_executable_and_streams_text()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var factory = new FakeAcpClientFactory();
            var claude = new FakeClaudeCodeAction();
            var environment = new Dictionary<string, string>
            {
                ["ANTHROPIC_BASE_URL"] = "https://api.deepseek.com/anthropic",
                ["ANTHROPIC_AUTH_TOKEN"] = "secret",
                ["ANTHROPIC_MODEL"] = "deepseek-flash[1m]"
            };
            var runner = CreateRunner(context, factory, out var endpoints, claude);
            var request = CreateRequest(
                context,
                environment,
                AgentAcpLaunchMode.Native,
                executable: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            await WaitUntilAsync(() => claude.Run is not null);
            var native = claude.Run!;
            native.Emit(new ClaudeCodeTextUpdate("hello from native"));
            native.Finish(new ClaudeCodeRunResult(
                "native-session",
                Succeeded: true,
                StopReason: "end_turn",
                Text: "hello from native",
                Error: null));

            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AgentAttemptState.Completed, result.State);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("hello from native", result.Message);
            Assert.Equal("native-session", result.SessionId);

            var started = Assert.IsType<ClaudeCodeRunRequest>(claude.Request);
            Assert.Equal("claude", started.Executable);
            Assert.Equal("Do the stage.", started.Prompt);
            Assert.Equal(Path.GetFullPath(context.Project.RootPath), started.WorkingDirectory);
            Assert.Equal(environment, started.Environment);
            var server = Assert.Single(started.McpServers);
            Assert.Equal("aiko", server.Name);
            Assert.Equal("http", server.Type);
            Assert.Equal(endpoints.Endpoint.Url, server.Url);
            var header = Assert.Single(server.Headers!);
            Assert.Equal("Authorization", header.Name);
            Assert.Equal("Bearer scoped-token", header.Value);

            // No ACP client was opened for a native turn.
            Assert.Null(factory.Options);
            Assert.Equal("scoped-token", Assert.Single(endpoints.Revoked).AccessToken);
            var lines = await new SqliteExecutionLogStore(context.Database, context.Catalog)
                .ReadAsync(context.Project.Id, request.ExecutionId, 0, 10, CancellationToken.None);
            Assert.Equal("hello from native", Assert.Single(lines).Text);
            Assert.False(runner.IsRunning(request.ExecutionId));
        });
    }

    [Fact]
    public async Task A_native_bash_request_is_judged_inside_the_project()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var claude = new FakeClaudeCodeAction();
            var runner = CreateRunner(
                context,
                new FakeAcpClientFactory(),
                out _,
                claude);
            var request = CreateRequest(
                context,
                environment: null,
                AgentAcpLaunchMode.Native,
                executable: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            await WaitUntilAsync(() => claude.Request is not null);

            var permission = claude.Request!.OnPermission!;
            var inside = new ClaudeCodePermissionRequest(
                "Bash",
                "tool-1",
                JsonSerializer.SerializeToElement(new { command = "dotnet build" }),
                null,
                null);
            var outside = new ClaudeCodePermissionRequest(
                "Bash",
                "tool-2",
                JsonSerializer.SerializeToElement(new { command = "cat ../secret.txt" }),
                null,
                null);

            Assert.True(await permission(inside, CancellationToken.None));
            Assert.False(await permission(outside, CancellationToken.None));

            claude.Run!.Finish(new ClaudeCodeRunResult(
                "native-session",
                Succeeded: true,
                StopReason: "end_turn",
                Text: "done",
                Error: null));
            await handle.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        });
    }

    [Fact]
    public async Task A_native_rate_limited_turn_is_classified_as_rate_limited()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var claude = new FakeClaudeCodeAction();
            var runner = CreateRunner(
                context,
                new FakeAcpClientFactory(),
                out _,
                claude);
            var request = CreateRequest(
                context,
                environment: null,
                AgentAcpLaunchMode.Native,
                executable: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            await WaitUntilAsync(() => claude.Run is not null);
            claude.Run!.Finish(new ClaudeCodeRunResult(
                "native-session",
                Succeeded: false,
                StopReason: "error",
                Text: null,
                Error: "usage limit reached"));

            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AgentAttemptState.RateLimited, result.State);
            Assert.Equal(1, result.ExitCode);
        });
    }

    [Fact]
    public async Task Stopping_a_native_run_cancels_it()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var claude = new FakeClaudeCodeAction();
            var runner = CreateRunner(
                context,
                new FakeAcpClientFactory(),
                out _,
                claude);
            var request = CreateRequest(
                context,
                environment: null,
                AgentAcpLaunchMode.Native,
                executable: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            await WaitUntilAsync(() => claude.Run is not null);
            await runner.StopAsync(request.ExecutionId, "stop", CancellationToken.None);
            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(AgentAttemptState.Cancelled, result.State);
            Assert.True(claude.Run!.Cancelled);
            await WaitUntilAsync(() => !runner.IsRunning(request.ExecutionId));
        });
    }

    [Fact]
    public async Task A_native_start_failure_names_the_cli()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var claude = new FakeClaudeCodeAction
            {
                StartError = new InvalidOperationException("The system cannot find the file specified.")
            };
            var runner = CreateRunner(
                context,
                new FakeAcpClientFactory(),
                out _,
                claude);
            var request = CreateRequest(
                context,
                environment: null,
                AgentAcpLaunchMode.Native,
                executable: null);

            var handle = await runner.StartAsync(request, CancellationToken.None);
            var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AgentAttemptState.Failed, result.State);
            Assert.Contains("claude CLI", result.Message, StringComparison.Ordinal);
            Assert.Contains("cannot find the file", result.Message, StringComparison.Ordinal);
        });
    }

    private static AgentProcessRunner CreateRunner(
        TestContext context,
        FakeAcpClientFactory factory,
        out FakeMcpEndpoint endpoints,
        FakeClaudeCodeAction? claude = null)
    {
        endpoints = new FakeMcpEndpoint();
        return new AgentProcessRunner(
            factory,
            claude ?? new FakeClaudeCodeAction(),
            endpoints,
            new SqliteExecutionLogStore(context.Database, context.Catalog),
            context.Catalog,
            [new ClaudeCodeAgentAdapter()],
            new AgentLaunchRegistry());
    }

    private static AgentRunRequest CreateRequest(
        TestContext context,
        IReadOnlyDictionary<string, string>? environment,
        AgentAcpLaunchMode mode = AgentAcpLaunchMode.Command,
        string? executable = "node") =>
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
                    Executable: executable,
                    Args: executable is null ? [] : ["agent.js"],
                    Environment: environment,
                    Mode: mode),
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

    private sealed class FakeClaudeCodeAction : IClaudeCodeAction
    {
        public ClaudeCodeRunRequest? Request { get; private set; }

        public FakeClaudeCodeRun? Run { get; private set; }

        public Exception? StartError { get; init; }

        public Task<ClaudeCodeAvailability> ProbeAsync(
            string executable,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ClaudeCodeAvailability(executable, true, "1.0.0", null));

        public Task<IClaudeCodeRun> StartAsync(
            ClaudeCodeRunRequest request,
            CancellationToken cancellationToken)
        {
            if (StartError is not null)
            {
                throw StartError;
            }

            Request = request;
            Run = new FakeClaudeCodeRun();
            return Task.FromResult<IClaudeCodeRun>(Run);
        }
    }

    private sealed class FakeClaudeCodeRun : IClaudeCodeRun
    {
        private readonly Channel<ClaudeCodeUpdate> _updates =
            Channel.CreateUnbounded<ClaudeCodeUpdate>();
        private readonly TaskCompletionSource<ClaudeCodeRunResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string SessionId => "native-session";

        public ChannelReader<ClaudeCodeUpdate> Updates => _updates.Reader;

        public Task<ClaudeCodeRunResult> Completion => _completion.Task;

        public bool Cancelled { get; private set; }

        public void Emit(ClaudeCodeUpdate update) => _updates.Writer.TryWrite(update);

        public void Finish(ClaudeCodeRunResult result)
        {
            _updates.Writer.TryComplete();
            _completion.TrySetResult(result);
        }

        public ValueTask CancelAsync()
        {
            Cancelled = true;
            Finish(new ClaudeCodeRunResult(
                SessionId,
                Succeeded: false,
                StopReason: "cancelled",
                Text: null,
                Error: null));
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Finish(new ClaudeCodeRunResult(
                SessionId,
                Succeeded: false,
                StopReason: "disposed",
                Text: null,
                Error: "The run was disposed."));
            return ValueTask.CompletedTask;
        }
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
