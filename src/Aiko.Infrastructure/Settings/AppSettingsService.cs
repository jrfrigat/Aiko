using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Aiko.Domain.Prioritization;

namespace Aiko.Infrastructure.Settings;

/// <summary>
/// Resolves the settings a project runs with: its own document, or the built-in safe defaults for a
/// section it does not state. The installation document supplies one level below the project, and only
/// for the launch mode - every other section still belongs to the project.
/// </summary>
public sealed class AppSettingsService(IAppSettingsStore store) : IAppSettingsService
{
    /// <inheritdoc />
    public async ValueTask<AppSettingsView> LoadAsync(
        string? projectId,
        CancellationToken cancellationToken)
    {
        var user = await store.ReadUserAsync(cancellationToken);
        var project = projectId is null
            ? null
            : await store.ReadProjectAsync(projectId, cancellationToken);

        var execution = project?.Execution ?? ExecutionSettings.SafeDefault;
        var executionSource = project?.Execution is null
            ? AppSettingsSources.Default
            : AppSettingsSources.Project;

        var priority = project?.Priority ?? PrioritySettings.SafeDefault;
        var prioritySource = project?.Priority is null
            ? AppSettingsSources.Default
            : AppSettingsSources.Project;

        var launch = project?.Launch ?? user?.Launch ?? LaunchSettings.SafeDefault;
        var launchSource = project?.Launch is not null
            ? AppSettingsSources.Project
            : user?.Launch is not null
                ? AppSettingsSources.User
                : AppSettingsSources.Default;

        return new AppSettingsView(
            projectId is null ? user : project,
            execution,
            executionSource,
            priority,
            prioritySource,
            launch,
            launchSource);
    }

    /// <inheritdoc />
    public async ValueTask<LaunchSettings> GetEffectiveLaunchAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var view = await LoadAsync(projectId, cancellationToken);
        return view.EffectiveLaunch;
    }

    /// <inheritdoc />
    public async ValueTask<ExecutionSettings> GetEffectiveExecutionAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var view = await LoadAsync(projectId, cancellationToken);
        return view.EffectiveExecution;
    }

    /// <inheritdoc />
    public async ValueTask<PrioritySettings> GetEffectivePriorityAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var view = await LoadAsync(projectId, cancellationToken);
        return view.EffectivePriority;
    }

    /// <inheritdoc />
    public async ValueTask<CrossProjectSettings> GetEffectiveCrossProjectAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        // Read through the store rather than the view: the policy is a single section, and a project that does
        // not state one gets the safe default, which is what "silence means no" reads as.
        var project = await store.ReadProjectAsync(projectId, cancellationToken);
        return project?.CrossProject ?? CrossProjectSettings.SafeDefault;
    }

    /// <inheritdoc />
    public async ValueTask<ReleaseSettings> GetEffectiveReleaseAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        // Read through the store, like the cross-project policy: the release section is a single section, and
        // a project that does not state one gets the safe default rather than another project's address.
        var project = await store.ReadProjectAsync(projectId, cancellationToken);
        return project?.Release ?? ReleaseSettings.SafeDefault;
    }

    /// <inheritdoc />
    public async ValueTask<MemorySearchSettings> GetEffectiveMemorySearchAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        // Read through the store, like the other single-section reads: a project that states no section gets
        // the safe default, and the safe default here is "off".
        var project = await store.ReadProjectAsync(projectId, cancellationToken);
        return project?.MemorySearch ?? MemorySearchSettings.SafeDefault;
    }

    /// <inheritdoc />
    public ValueTask SaveProjectAsync(
        string projectId,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(settings);
        // Written settings are checked; settings read back are clamped by the calculator (see Validate).
        settings.Priority?.Validate();
        return store.SaveProjectAsync(
            projectId,
            settings with { SchemaVersion = AppSettings.CurrentSchemaVersion },
            cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Only the launch section is kept. The installation document is the one level above the project, and
    /// letting it carry execution policies would give every project a second, machine-wide place where those
    /// decisions could be changed without opening the project that owns them.
    /// </remarks>
    public ValueTask SaveUserAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return store.SaveUserAsync(
            new AppSettings(
                AppSettings.CurrentSchemaVersion,
                Launch: settings.Launch),
            cancellationToken);
    }
}
