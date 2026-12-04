namespace Aiko.Application.Agents;

/// <summary>Persistence of the user-level and project-level agent configuration files.</summary>
public interface IAgentConfigStore
{
    /// <summary>Reads the user-level document, or null when the instance has none.</summary>
    ValueTask<AgentConfig?> ReadUserAsync(string instanceId, CancellationToken cancellationToken);

    /// <summary>Reads the project-level document, or null when the project has none.</summary>
    ValueTask<AgentConfig?> ReadProjectAsync(
        string projectId,
        string instanceId,
        CancellationToken cancellationToken);

    /// <summary>Writes the user-level document atomically.</summary>
    ValueTask SaveUserAsync(AgentConfig config, CancellationToken cancellationToken);

    /// <summary>Writes the project-level document atomically.</summary>
    ValueTask SaveProjectAsync(
        string projectId,
        AgentConfig config,
        CancellationToken cancellationToken);

    /// <summary>Removes the user-level document, saying whether one was there.</summary>
    ValueTask<bool> DeleteUserAsync(string instanceId, CancellationToken cancellationToken);

    /// <summary>Removes the project-level document, saying whether one was there.</summary>
    ValueTask<bool> DeleteProjectAsync(
        string projectId,
        string instanceId,
        CancellationToken cancellationToken);

    /// <summary>Lists the instance ids that have a user-level document.</summary>
    ValueTask<IReadOnlyList<string>> ListUserAsync(CancellationToken cancellationToken);

    /// <summary>Lists the instance ids that have a project-level document.</summary>
    ValueTask<IReadOnlyList<string>> ListProjectAsync(string projectId, CancellationToken cancellationToken);
}
