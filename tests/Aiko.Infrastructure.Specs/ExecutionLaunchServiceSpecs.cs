using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Domain.Execution;
using Aiko.Infrastructure.Execution;
using Aiko.Infrastructure.Projects;
using Aiko.Infrastructure.Settings;
using Aiko.Infrastructure.Storage;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// The launch service: it records the execution and then follows the launch mode - manual, confirmation or
/// automatic - with the configured agent instance.
/// </summary>
public sealed class ExecutionLaunchServiceSpecs
{
    [Fact]
    public async Task Automatic_mode_starts_the_chosen_instance_with_its_environment()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Automatic);
            var environment = new Dictionary<string, string>
            {
                ["ANTHROPIC_BASE_URL"] = "https://api.deepseek.com/anthropic",
                ["ANTHROPIC_MODEL"] = "deepseek-flash[1m]"
            };
            var configs = new FakeAgentConfigs(Agent(environment));
            var runner = new FakeRunner();
            var service = CreateService(context, settings, configs, runner);
            var card = await SaveCardAsync(context);

            var execution = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);

            var request = Assert.Single(runner.Started);
            Assert.Equal("claude-ds", request.Agent.Id);
            Assert.Equal(environment, request.Agent.Acp!.Environment);
            Assert.Equal(Path.GetFullPath(context.Project.RootPath), request.WorkspaceRoot);
            Assert.Contains(execution.Id, request.Prompt, StringComparison.Ordinal);
            Assert.Contains("Do not call aiko_start_stage", request.Prompt, StringComparison.Ordinal);
            Assert.Equal(StageExecutionState.Running, execution.State);
        });
    }

    [Fact]
    public async Task Manual_mode_records_the_run_and_starts_nothing()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Manual);
            var runner = new FakeRunner();
            var service = CreateService(context, settings, new FakeAgentConfigs(Agent(null)), runner);
            var card = await SaveCardAsync(context);

            var execution = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);

            Assert.Empty(runner.Started);
            Assert.Equal(StageExecutionState.Running, execution.State);
        });
    }

    [Fact]
    public async Task Manual_confirm_waits_and_launches_only_when_asked()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.ManualConfirm);
            var runner = new FakeRunner();
            var service = CreateService(context, settings, new FakeAgentConfigs(Agent(null)), runner);
            var card = await SaveCardAsync(context);

            var waiting = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);
            Assert.Equal(StageExecutionState.WaitingForUser, waiting.State);
            Assert.Empty(runner.Started);

            var launched = await service.LaunchAsync(waiting.Id, CancellationToken.None);
            Assert.Equal(StageExecutionState.Running, launched.State);
            var request = Assert.Single(runner.Started);
            Assert.Equal("claude-ds", request.Agent.Id);
        });
    }

    [Fact]
    public async Task Pausing_stops_the_process_and_pauses_the_run()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Automatic);
            var runner = new FakeRunner
            {
                Pending = new TaskCompletionSource<AgentRunResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            var service = CreateService(context, settings, new FakeAgentConfigs(Agent(null)), runner);
            var card = await SaveCardAsync(context);

            var execution = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);
            var paused = await service.PauseAsync(execution.Id, "pause", CancellationToken.None);

            Assert.Equal(StageExecutionState.Paused, paused.State);
            Assert.Contains(execution.Id, runner.Stopped);
        });
    }

    [Fact]
    public async Task Automatic_mode_refuses_an_instance_that_cannot_be_started()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Automatic);
            var runner = new FakeRunner();
            var service = CreateService(context, settings, new FakeAgentConfigs(Agent(launchable: false)), runner);
            var card = await SaveCardAsync(context);

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await service.StartAsync(
                    card.Reference,
                    "implementation",
                    "claude-code",
                    "claude-ds",
                    CancellationToken.None));

            Assert.Empty(runner.Started);
        });
    }

    [Fact]
    public async Task Rate_limit_hands_off_to_the_next_allowed_instance()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Automatic);
            var first = Agent();
            var second = Agent() with
            {
                Id = "claude-sub",
                DisplayName = "Claude subscription",
                Priority = 5
            };
            var runner = new FakeRunner { RateLimitFirst = true };
            var service = CreateService(
                context,
                settings,
                new FakeAgentConfigs(first, second),
                runner);
            var card = await SaveCardAsync(context);

            var execution = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);
            await WaitUntilAsync(() => runner.Started.Count == 2);

            Assert.Equal("claude-ds", runner.Started[0].Agent.Id);
            Assert.Equal("claude-sub", runner.Started[1].Agent.Id);
            var updated = await context.Executions.FindAsync(execution.Id, CancellationToken.None);
            Assert.Contains(
                updated!.Attempts,
                attempt => StringComparer.Ordinal.Equals(attempt.AgentInstanceId, "claude-sub"));
        });
    }

    [Fact]
    public async Task A_rate_limit_with_no_next_agent_leaves_the_run_needing_attention()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Automatic);
            var runner = new FakeRunner { RateLimitFirst = true };
            var service = CreateService(
                context,
                settings,
                new FakeAgentConfigs(Agent()),
                runner);
            var card = await SaveCardAsync(context);

            var execution = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);

            StageExecutionState? state = null;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                state = (await context.Executions.FindAsync(execution.Id, CancellationToken.None))?.State;
                if (state is StageExecutionState.NeedsAttention)
                {
                    break;
                }

                await Task.Delay(20);
            }

            Assert.Equal(StageExecutionState.NeedsAttention, state);
            Assert.Single(runner.Started);
        });
    }

    [Fact]
    public async Task Starting_a_stage_whose_agent_is_already_running_returns_the_same_run()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var settings = await SaveModeAsync(context, AgentLaunchMode.Automatic);
            var pending = new TaskCompletionSource<AgentRunResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new FakeRunner { Pending = pending };
            var service = CreateService(context, settings, new FakeAgentConfigs(Agent(null)), runner);
            var card = await SaveCardAsync(context);

            var first = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);
            var again = await service.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                "claude-ds",
                CancellationToken.None);

            Assert.Equal(first.Id, again.Id);
            Assert.Single(runner.Started);
            Assert.Single(again.Attempts);
        });
    }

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

    private static ExecutionLaunchService CreateService(
        TestContext context,
        IAppSettingsService settings,
        IAgentConfigService configs,
        FakeRunner runner) =>
        new(
            context.Catalog,
            context.Cards,
            new FileProjectDefinitionStore(context.Catalog),
            settings,
            configs,
            context.Executions,
            runner);

    private static async Task<AppSettingsService> SaveModeAsync(
        TestContext context,
        AgentLaunchMode mode)
    {
        var paths = new AikoDataPaths(context.Database.DatabasePath);
        var service = new AppSettingsService(new FileAppSettingsStore(context.Catalog, paths));
        await service.SaveProjectAsync(
            context.Project.Id,
            new AppSettings(
                AppSettings.CurrentSchemaVersion,
                Launch: new LaunchSettings(mode)),
            CancellationToken.None);
        return service;
    }

    private static async Task<Card> SaveCardAsync(TestContext context)
    {
        var card = InfrastructureSpecs.CreateCard(
            context.Project.Id,
            $"TASK-LAUNCH-{Guid.NewGuid():N}"[..20],
            1);
        await context.Cards.SaveAsync(card, 0, CancellationToken.None);
        return card;
    }

    private static EffectiveAgentConfig Agent(
        IReadOnlyDictionary<string, string>? environment = null,
        bool launchable = true) =>
        new(
            Id: "claude-ds",
            Enabled: true,
            Transport: launchable ? AgentTransport.Acp : AgentTransport.Command,
            Fallback: AgentTransport.Command,
            Priority: 10,
            Capabilities: AgentCapabilityProfile.Default,
            Acp: launchable
                ? new AgentAcpConfig(
                    Executable: "node",
                    Args: ["agent.js"],
                    Environment: environment)
                : null,
            Sdk: null,
            CommandClaim: true,
            SupportedTransports: launchable
                ? [AgentTransport.Command, AgentTransport.Acp]
                : [AgentTransport.Command],
            Sources: new Dictionary<string, AgentConfigSource>(),
            AdapterId: "claude-code",
            DisplayName: "Claude DS");

    private sealed class FakeAgentConfigs : IAgentConfigService
    {
        private readonly IReadOnlyList<EffectiveAgentConfig> agents;

        public FakeAgentConfigs(params EffectiveAgentConfig[] agents) => this.agents = agents;

        public ValueTask<EffectiveAgentConfig> GetEffectiveAsync(
            string? projectId,
            string instanceId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                agents.FirstOrDefault(agent =>
                    StringComparer.OrdinalIgnoreCase.Equals(agent.Id, instanceId))
                ?? throw new KeyNotFoundException($"Unknown agent instance: {instanceId}"));

        public ValueTask<IReadOnlyList<EffectiveAgentConfig>> ListEffectiveAsync(
            string? projectId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(agents);

        public ValueTask SaveUserAsync(AgentConfig config, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask SaveProjectAsync(
            string projectId,
            AgentConfig config,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<bool> DeleteUserAsync(
            string instanceId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<bool> DeleteProjectAsync(
            string projectId,
            string instanceId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Validate(EffectiveAgentConfig config)
        {
        }
    }

    private sealed class FakeRunner : IAgentProcessRunner
    {
        private readonly HashSet<string> running = new(StringComparer.Ordinal);

        public List<AgentRunRequest> Started { get; } = [];

        public List<string> Stopped { get; } = [];

        public TaskCompletionSource<AgentRunResult>? Pending { get; init; }

        public bool RateLimitFirst { get; init; }

        public ValueTask<AgentRunHandle> StartAsync(
            AgentRunRequest request,
            CancellationToken cancellationToken)
        {
            Started.Add(request);
            running.Add(request.ExecutionId);
            var completion = Pending?.Task
                ?? (RateLimitFirst && Started.Count == 1
                    ? Task.FromResult(new AgentRunResult(
                        AgentAttemptState.RateLimited,
                        1,
                        "rate limit",
                        "session"))
                    : Task.FromResult(new AgentRunResult(
                        AgentAttemptState.Completed,
                        0,
                        "done",
                        "session")));
            _ = completion.ContinueWith(
                _ => running.Remove(request.ExecutionId),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return ValueTask.FromResult(new AgentRunHandle(request.ExecutionId, completion));
        }

        public ValueTask StopAsync(
            string executionId,
            string reason,
            CancellationToken cancellationToken)
        {
            Stopped.Add(executionId);
            running.Remove(executionId);
            return ValueTask.CompletedTask;
        }

        public bool IsRunning(string executionId) => running.Contains(executionId);
    }
}
