namespace Aiko.Application.Contracts;

/// <summary>
/// Persistence of settings: the .aiko/settings.json a project owns, and the installation-level document
/// that carries the launch mode.
/// </summary>
/// <remarks>
/// The installation document is deliberately narrow: the launch mode is the one decision that belongs to
/// the person at the machine rather than to a project, and it is read as the level below the project. Every
/// other section still comes from the project's own file, so a project remains the owner of its behaviour.
/// </remarks>
public interface IAppSettingsStore
{
    /// <summary>
    /// Reads the project-local settings or returns null when the project has none
    /// (every section then falls back to the built-in safe defaults).
    /// </summary>
    ValueTask<AppSettings?> ReadProjectAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically saves the project-local settings.
    /// </summary>
    ValueTask SaveProjectAsync(string projectId, AppSettings settings, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the installation-level settings or returns null when the machine states none.
    /// </summary>
    ValueTask<AppSettings?> ReadUserAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Atomically saves the installation-level settings.
    /// </summary>
    ValueTask SaveUserAsync(AppSettings settings, CancellationToken cancellationToken);
}
