namespace Aiko.Application.Agents;

/// <summary>What a launch probe found on this machine.</summary>
/// <param name="Executable">The executable that was probed.</param>
/// <param name="Available">Whether it started and reported its version.</param>
/// <param name="Version">What it printed, when it ran.</param>
/// <param name="Error">Why the probe failed, when it did.</param>
public sealed record AgentLaunchProbe(
    string Executable,
    bool Available,
    string? Version,
    string? Error);
