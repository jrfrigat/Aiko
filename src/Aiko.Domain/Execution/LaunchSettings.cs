namespace Aiko.Domain.Execution;

/// <summary>
/// How much of starting an agent Aiko takes on: the launch mode a project or the installation states.
/// </summary>
/// <param name="AgentLaunchMode">
/// The mode in force at this level. <see cref="AgentLaunchMode.Manual"/> keeps the launch the person's,
/// so a level that states nothing behaves as it did before the setting existed.
/// </param>
public sealed record LaunchSettings(AgentLaunchMode AgentLaunchMode = AgentLaunchMode.Manual)
{
    /// <summary>
    /// The safe default: Aiko starts nothing until the person says so.
    /// </summary>
    public static LaunchSettings SafeDefault { get; } = new();
}
