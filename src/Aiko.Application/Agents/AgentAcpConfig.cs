namespace Aiko.Application.Agents;

/// <summary>How Aiko launches or connects to an agent over ACP.</summary>
/// <param name="Executable">The agent's ACP executable, or the launcher that starts it.</param>
/// <param name="Args">Arguments for <paramref name="Executable"/>.</param>
/// <param name="Protocol">ACP protocol version the adapter speaks.</param>
/// <param name="StartTimeoutSeconds">How long the launch and initialize may take.</param>
/// <param name="TurnTimeoutMinutes">How long one prompt may run before the session is treated as stuck.</param>
/// <param name="Environment">Environment variables added to the agent process.</param>
/// <param name="SecretKeys">
/// Keys of <paramref name="Environment"/> whose values are secrets. Null means the key names decide, so a
/// document written before the split keeps its tokens masked and its public settings visible.
/// </param>
/// <param name="Mode">
/// How the executable was chosen: a command, a native bridge or the npm adapter. Null means the layer did
/// not state it, so the mode is inherited or inferred from <paramref name="Executable"/>.
/// </param>
public sealed record AgentAcpConfig(
    string? Executable = null,
    IReadOnlyList<string>? Args = null,
    string Protocol = "v1",
    int StartTimeoutSeconds = 30,
    int TurnTimeoutMinutes = 120,
    IReadOnlyDictionary<string, string>? Environment = null,
    IReadOnlyList<string>? SecretKeys = null,
    AgentAcpLaunchMode? Mode = null);
