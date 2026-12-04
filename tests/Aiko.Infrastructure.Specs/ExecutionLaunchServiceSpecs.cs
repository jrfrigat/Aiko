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

    private sealed class FakeAgentConfigs(EffectiveAgentConfig agent) : IAgentConfigService
    {
        public ValueTask<EffectiveAgentConfig> GetEffectiveAsync(
            string? projectId,
            string instanceId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(agent);

        public ValueTask<IReadOnlyList<EffectiveAgentConfig>> ListEffectiveAsync(
            string? projectId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<EffectiveAgentConfig>>([agent]);

        public ValueTask SaveUserAsync(AgentConfig config, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask SaveProjectAsync(
            string projectId,
            AgentConfig config,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Validate(EffectiveAgentConfig config)
        {
        }
    }

    private sealed class FakeRunner : IAgentProcessRunner
    {
        public List<AgentRunRequest> Started { get; } = [];

        public List<string> Stopped { get; } = [];

        public TaskCompletionSource<AgentRunResult>? Pending { get; init; }

        public ValueTask<AgentRunHandle> StartAsync(
            AgentRunRequest request,
            CancellationToken cancellationToken)
        {
            Started.Add(request);
            var completion = Pending?.Task
                ?? Task.FromResult(new AgentRunResult(
                    AgentAttemptState.Completed,
                    0,
                    "done",
                    "session"));
            return ValueTask.FromResult(new AgentRunHandle(request.ExecutionId, completion));
        }

        public ValueTask StopAsync(
            string executionId,
            string reason,
            CancellationToken cancellationToken)
        {
            Stopped.Add(executionId);
            return ValueTask.CompletedTask;
        }

        public bool IsRunning(string executionId) => false;
    }
}
