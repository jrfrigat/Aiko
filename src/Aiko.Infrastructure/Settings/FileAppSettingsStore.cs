using System.Text.Json;
using Aiko.Application.Contracts;
using Aiko.Infrastructure.Projects;
using Aiko.Infrastructure.Storage;

namespace Aiko.Infrastructure.Settings;

/// <summary>
/// File-based application settings: the project-local .aiko/settings.json and the installation-level
/// app-settings.json, written atomically with source-generated JSON.
/// </summary>
public sealed class FileAppSettingsStore(IProjectCatalog projects, AikoDataPaths? dataPaths = null) : IAppSettingsStore
{
    /// <inheritdoc />
    public async ValueTask<AppSettings?> ReadProjectAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var path = await GetProjectSettingsPathAsync(projectId, cancellationToken);
        return await ReadAsync(path, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<AppSettings?> ReadUserAsync(CancellationToken cancellationToken) =>
        dataPaths is null
            ? ValueTask.FromResult<AppSettings?>(null)
            : ReadAsync(dataPaths.ApplicationSettingsPath, cancellationToken);

    /// <inheritdoc />
    public async ValueTask SaveUserAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (dataPaths is null)
        {
            throw new InvalidOperationException(
                "This host has no installation settings path, so the user settings cannot be written.");
        }

        await WriteAtomicallyAsync(dataPaths.ApplicationSettingsPath, settings, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask SaveProjectAsync(
        string projectId,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(settings);
        var path = await GetProjectSettingsPathAsync(projectId, cancellationToken);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await WriteAtomicallyAsync(path, settings, cancellationToken);
    }

    private static async ValueTask<AppSettings?> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync(
            input,
            SettingsJsonContext.Default.AppSettings,
            cancellationToken);
    }

    private async ValueTask<string> GetProjectSettingsPathAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        var project = await projects.FindAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {projectId}");
        return Path.Combine(AikoProjectPaths.DataRoot(project.RootPath), "settings.json");
    }

    private static async ValueTask WriteAtomicallyAsync(
        string path,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(
                    output,
                    settings,
                    AikoJson.Settings,
                    cancellationToken);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
