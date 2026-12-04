using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Aiko.Domain.Workflow;
using Aiko.Infrastructure.Execution;
using Aiko.Infrastructure.Settings;
using Aiko.Infrastructure.Storage;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// A start takes the workspace mode from the project's settings and records what it got; a handoff keeps
/// the same workspace.
/// </summary>
public sealed class WorkspaceStartSpecs
{
    [Fact]
    public async Task Start_records_the_worktree_and_handoff_keeps_it()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var paths = new AikoDataPaths(context.Database.DatabasePath);
            var settings = new AppSettingsService(new FileAppSettingsStore(context.Catalog, paths));
            await settings.SaveProjectAsync(
                context.Project.Id,
                new AppSettings(
                    AppSettings.CurrentSchemaVersion,
                    new ExecutionSettings(
                        WorkspaceMode.Worktree,
                        1,
                        ActionPolicy.Ask,
                        ActionPolicy.Deny)),
                CancellationToken.None);

            var strategy = new RecordingWorkspaceStrategy();
            var coordinator = new SqliteExecutionCoordinator(
                context.Catalog,
                context.Cards,
                context.Database,
                settings,
                context.Events,
                definitions: null,
                workspaceStrategy: strategy);
            var card = InfrastructureSpecs.CreateCard(
                context.Project.Id,
                $"TASK-WORKSPACE-{Guid.NewGuid():N}"[..24],
                1);
            await context.Cards.SaveAsync(card, 0, CancellationToken.None);

            var execution = await coordinator.StartAsync(
                card.Reference,
                "implementation",
                "claude-code",
                CancellationToken.None);

            Assert.Equal(WorkspaceMode.Worktree, strategy.RequestedMode);
            Assert.Equal(WorkspaceMode.Worktree, execution.WorkspaceMode);
            Assert.Equal(strategy.Path, execution.WorkspacePath);

            var handedOff = await coordinator.HandoffAsync(
                execution.Id,
                "codex",
                "codex-local",
                CancellationToken.None);
            Assert.Equal(execution.WorkspacePath, handedOff.WorkspacePath);
            Assert.Equal(WorkspaceMode.Worktree, handedOff.WorkspaceMode);
            Assert.Equal("codex-local", handedOff.CurrentAttempt?.AgentInstanceId);
        });
    }

    private sealed class RecordingWorkspaceStrategy : IWorkspaceStrategy
    {
        public string Path { get; private set; } = string.Empty;

        public WorkspaceMode? RequestedMode { get; private set; }

        public ValueTask<WorkspacePreparation> PrepareAsync(
            string projectId,
            string projectRoot,
            string executionId,
            WorkspaceMode mode,
            CancellationToken cancellationToken)
        {
            RequestedMode = mode;
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "Aiko.Specs",
                "worktrees",
                projectId,
                executionId);
            return ValueTask.FromResult(new WorkspacePreparation(Path, mode));
        }
    }
}
