namespace Aiko.Application.Agents;

/// <summary>How an agent's ACP transport is launched.</summary>
public enum AgentAcpLaunchMode
{
    /// <summary>
    /// A command and its arguments, entered by the person. Configurations written before the launch mode
    /// existed keep running this way, but the editor no longer offers it.
    /// </summary>
    Command,

    /// <summary>
    /// Claude Code started directly by Capastrum, with no ACP client and no bridge executable.
    /// </summary>
    Native,

    /// <summary>The npm adapter started through <c>npx</c>.</summary>
    Npx
}

/// <summary>
/// Resolves an ACP launch mode into the executable and arguments Aiko stores and starts.
/// </summary>
public static class AgentAcpLaunch
{
    /// <summary>The launcher the npm adapter runs through.</summary>
    public const string NpxExecutable = "npx";

    /// <summary>The npm package that provides the Claude Code ACP adapter, unless a configuration names another.</summary>
    public const string DefaultNpxPackage = "@zed-industries/claude-code-acp";

    /// <summary>The adapter whose native mode is the Capastrum Claude Code action.</summary>
    public const string ClaudeCodeAdapterId = "claude-code";

    /// <summary>The Claude Code CLI the native action runs.</summary>
    public const string NativeExecutable = "claude";

    /// <summary>
    /// The mode a configuration runs with: the stored one, or the one its executable implies for a
    /// configuration written before the mode existed.
    /// </summary>
    /// <param name="config">The ACP configuration, or null.</param>
    /// <returns>
    /// The stored mode; the npm adapter when the executable is npx; the native action when no executable is
    /// stated; a command otherwise.
    /// </returns>
    public static AgentAcpLaunchMode ModeOf(AgentAcpConfig? config) =>
        config?.Mode ?? (IsNpxLauncher(config?.Executable)
            ? AgentAcpLaunchMode.Npx
            : string.IsNullOrWhiteSpace(config?.Executable)
                ? AgentAcpLaunchMode.Native
                : AgentAcpLaunchMode.Command);

    /// <summary>Whether an adapter is the Claude Code adapter the native action runs.</summary>
    /// <param name="adapterId">The adapter id, or null.</param>
    /// <returns>True when the native Capastrum action can run this adapter.</returns>
    public static bool IsClaudeCodeAdapter(string? adapterId) =>
        StringComparer.OrdinalIgnoreCase.Equals(adapterId, ClaudeCodeAdapterId);

    /// <summary>Whether a launch mode asks the person for an executable and arguments.</summary>
    /// <param name="mode">The launch mode.</param>
    /// <returns>True for the command mode only: npx asks for a package and native needs no launcher.</returns>
    public static bool RequiresExecutable(AgentAcpLaunchMode mode) =>
        mode == AgentAcpLaunchMode.Command;

    /// <summary>The npm package a configuration names, or the default Claude Code adapter.</summary>
    /// <param name="config">The ACP configuration, or null.</param>
    /// <returns>The package after <c>-y</c>, or <see cref="DefaultNpxPackage"/>.</returns>
    public static string PackageOf(AgentAcpConfig? config)
    {
        var args = config?.Args;
        return args is { Count: > 1 } && string.Equals(args[0], "-y", StringComparison.Ordinal)
            ? args[1]
            : DefaultNpxPackage;
    }

    /// <summary>Whether an executable is the npx launcher.</summary>
    /// <param name="executable">The executable to check.</param>
    /// <returns>
    /// True when the file name is <c>npx</c> or <c>npx.cmd</c>, ignoring case, surrounding space and the
    /// directory it is written in.
    /// </returns>
    public static bool IsNpxLauncher(string? executable)
    {
        var name = executable?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var separator = name.LastIndexOfAny(['\\', '/']);
        var file = separator >= 0 ? name[(separator + 1)..] : name;
        return string.Equals(file, NpxExecutable, StringComparison.OrdinalIgnoreCase)
            || string.Equals(file, NpxExecutable + ".cmd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The executable and arguments an editor keeps when the launch mode changes.</summary>
    /// <param name="from">The mode the editor is leaving.</param>
    /// <param name="to">The mode the editor is entering.</param>
    /// <param name="executable">The executable in the editor.</param>
    /// <param name="arguments">The arguments in the editor, one per line.</param>
    /// <returns>
    /// The executable and arguments to keep. Leaving the npm adapter drops the generated npx launcher and
    /// its arguments; the other transitions keep the person's own values.
    /// </returns>
    public static (string Executable, string Arguments) SwitchDraft(
        AgentAcpLaunchMode from,
        AgentAcpLaunchMode to,
        string? executable,
        string? arguments)
    {
        if (from == AgentAcpLaunchMode.Npx && to != AgentAcpLaunchMode.Npx)
        {
            // The npx launcher and its arguments belong to that mode: carrying them into another mode
            // would send an npm command line to the native action or a custom command.
            return (IsNpxLauncher(executable) ? string.Empty : executable ?? string.Empty, string.Empty);
        }

        return (executable ?? string.Empty, arguments ?? string.Empty);
    }

    /// <summary>The executable and arguments a mode stores.</summary>
    /// <param name="mode">The chosen launch mode.</param>
    /// <param name="executable">The executable entered for the command mode.</param>
    /// <param name="arguments">The arguments entered for the command mode.</param>
    /// <param name="package">The npm package entered for Npx.</param>
    /// <returns>
    /// The executable and arguments Aiko starts. The native mode stores neither: Capastrum runs the
    /// <c>claude</c> CLI itself, so a path left from the old bridge mode is not carried forward.
    /// </returns>
    public static (string Executable, IReadOnlyList<string> Args) Resolve(
        AgentAcpLaunchMode mode,
        string? executable,
        IReadOnlyList<string>? arguments,
        string? package)
    {
        if (mode == AgentAcpLaunchMode.Npx)
        {
            var name = string.IsNullOrWhiteSpace(package) ? DefaultNpxPackage : package.Trim();
            return (NpxExecutable, ["-y", name]);
        }

        if (mode == AgentAcpLaunchMode.Native)
        {
            return (string.Empty, []);
        }

        return (
            string.IsNullOrWhiteSpace(executable) ? string.Empty : executable.Trim(),
            arguments ?? []);
    }
}
