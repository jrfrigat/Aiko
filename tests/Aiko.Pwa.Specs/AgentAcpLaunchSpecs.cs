using Aiko.Application.Agents;
using Aiko.Domain.Execution;
using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// Guards how the agent editor turns the chosen ACP launch into an executable and arguments.
/// </summary>
/// <remarks>
/// Capastrum offers a native bridge and the npm adapter; Aiko also lets a person write a command.
/// The mode is stored so the editor can show the choice again, while every launch path keeps reading
/// the executable and arguments it already knows.
/// </remarks>
public sealed class AgentAcpLaunchSpecs
{
    [Fact]
    public void A_stored_mode_wins_over_what_the_executable_implies()
    {
        var config = new AgentAcpConfig(Executable: "npx", Mode: AgentAcpLaunchMode.Native);

        Assert.Equal(AgentAcpLaunchMode.Native, AgentAcpLaunch.ModeOf(config));
    }

    [Fact]
    public void An_old_configuration_is_read_from_its_executable()
    {
        Assert.Equal(
            AgentAcpLaunchMode.Npx,
            AgentAcpLaunch.ModeOf(new AgentAcpConfig(
                Executable: "npx",
                Args: ["-y", "@zed-industries/claude-code-acp"])));
        Assert.Equal(
            AgentAcpLaunchMode.Npx,
            AgentAcpLaunch.ModeOf(new AgentAcpConfig(Executable: @"C:\Program Files\nodejs\npx.cmd")));
        Assert.Equal(
            AgentAcpLaunchMode.Command,
            AgentAcpLaunch.ModeOf(new AgentAcpConfig(Executable: "my-agent", Args: ["--acp"])));
        // A configuration without a launcher can only mean the native action; the old bridge needed a path.
        Assert.Equal(AgentAcpLaunchMode.Native, AgentAcpLaunch.ModeOf(null));
        Assert.Equal(
            AgentAcpLaunchMode.Native,
            AgentAcpLaunch.ModeOf(new AgentAcpConfig(Executable: "  ")));
    }

    [Fact]
    public void The_npm_package_comes_from_the_arguments_or_the_default()
    {
        Assert.Equal(
            "custom-adapter",
            AgentAcpLaunch.PackageOf(new AgentAcpConfig(Executable: "npx", Args: ["-y", "custom-adapter"])));
        Assert.Equal(
            AgentAcpLaunch.DefaultNpxPackage,
            AgentAcpLaunch.PackageOf(new AgentAcpConfig(Executable: "npx", Args: ["other"])));
        Assert.Equal(AgentAcpLaunch.DefaultNpxPackage, AgentAcpLaunch.PackageOf(null));
    }

    [Fact]
    public void Each_mode_stores_the_launcher_it_names()
    {
        var command = AgentAcpLaunch.Resolve(
            AgentAcpLaunchMode.Command,
            "my-agent",
            ["--acp", "--verbose"],
            null);
        Assert.Equal("my-agent", command.Executable);
        Assert.Equal(["--acp", "--verbose"], command.Args);

        // The native action runs the claude CLI itself: a bridge path left from the old mode is dropped.
        var native = AgentAcpLaunch.Resolve(
            AgentAcpLaunchMode.Native,
            @"C:\tools\ClaudeCodeAgentSample.exe",
            ["--model", "fast"],
            null);
        Assert.Equal(string.Empty, native.Executable);
        Assert.Empty(native.Args);

        var npx = AgentAcpLaunch.Resolve(AgentAcpLaunchMode.Npx, "ignored", ["stale"], null);
        Assert.Equal("npx", npx.Executable);
        Assert.Equal(["-y", AgentAcpLaunch.DefaultNpxPackage], npx.Args);

        var custom = AgentAcpLaunch.Resolve(AgentAcpLaunchMode.Npx, null, null, "custom-adapter");
        Assert.Equal(["-y", "custom-adapter"], custom.Args);
    }

    [Fact]
    public void Leaving_npx_drops_the_generated_launcher()
    {
        const string npxArguments = "-y\n@zed-industries/claude-code-acp";

        var native = AgentAcpLaunch.SwitchDraft(
            AgentAcpLaunchMode.Npx,
            AgentAcpLaunchMode.Native,
            "npx",
            npxArguments);
        Assert.Equal(string.Empty, native.Executable);
        Assert.Equal(string.Empty, native.Arguments);

        var command = AgentAcpLaunch.SwitchDraft(
            AgentAcpLaunchMode.Npx,
            AgentAcpLaunchMode.Command,
            @"C:\Program Files\nodejs\npx.cmd",
            npxArguments);
        Assert.Equal(string.Empty, command.Executable);
        Assert.Equal(string.Empty, command.Arguments);

        // A path the person already replaced is not the npx launcher, so only the generated arguments go.
        var custom = AgentAcpLaunch.SwitchDraft(
            AgentAcpLaunchMode.Npx,
            AgentAcpLaunchMode.Native,
            "my-bridge",
            npxArguments);
        Assert.Equal("my-bridge", custom.Executable);
        Assert.Equal(string.Empty, custom.Arguments);
    }

    [Fact]
    public void Switching_between_command_and_native_keeps_the_arguments()
    {
        var toNative = AgentAcpLaunch.SwitchDraft(
            AgentAcpLaunchMode.Command,
            AgentAcpLaunchMode.Native,
            "bridge",
            "--model\nfast");
        Assert.Equal("bridge", toNative.Executable);
        Assert.Equal("--model\nfast", toNative.Arguments);

        var toCommand = AgentAcpLaunch.SwitchDraft(
            AgentAcpLaunchMode.Native,
            AgentAcpLaunchMode.Command,
            "bridge",
            "--model");
        Assert.Equal("bridge", toCommand.Executable);
        Assert.Equal("--model", toCommand.Arguments);

        var toNpx = AgentAcpLaunch.SwitchDraft(
            AgentAcpLaunchMode.Native,
            AgentAcpLaunchMode.Npx,
            "bridge",
            "--model");
        Assert.Equal("bridge", toNpx.Executable);
        Assert.Equal("--model", toNpx.Arguments);
    }

    [Fact]
    public void Only_npx_and_native_are_offered_and_native_has_no_executable()
    {
        var page = Read("src", "Aiko.Pwa", "Pages", "AgentInstances.razor");

        Assert.Contains("<option value=\"Npx\">", page, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Native\">", page, StringComparison.Ordinal);
        Assert.Contains(
            "@if (editor.LaunchMode == AgentAcpLaunchMode.Command)",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "AgentAcpLaunch.RequiresExecutable(editor.LaunchMode)",
            page,
            StringComparison.Ordinal);
        Assert.Contains("AgentAcpPackage", page, StringComparison.Ordinal);
        Assert.Contains("AgentAcpNativeProbeMissing", page, StringComparison.Ordinal);
        Assert.DoesNotContain("AgentAcpNativeExecutable", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AgentAcpLaunchMode.Command, true)]
    [InlineData(AgentAcpLaunchMode.Native, false)]
    [InlineData(AgentAcpLaunchMode.Npx, false)]
    public void Only_the_command_mode_asks_for_an_executable(
        AgentAcpLaunchMode mode,
        bool expected)
    {
        Assert.Equal(expected, AgentAcpLaunch.RequiresExecutable(mode));
    }

    [Fact]
    public void A_native_instance_is_launchable_without_an_executable()
    {
        var native = Config(
            "claude-code-deepseek",
            "claude-code",
            new AgentAcpConfig(Mode: AgentAcpLaunchMode.Native));

        Assert.True(native.CanLaunch);
        Assert.False(
            Config("other", "codex", new AgentAcpConfig(Mode: AgentAcpLaunchMode.Native)).CanLaunch);

        var npm = Config(
            "claude-deepseek",
            "claude-code",
            new AgentAcpConfig(Executable: "npx", Mode: AgentAcpLaunchMode.Npx));
        Assert.True(npm.CanLaunch);
        var command = Config(
            "claude-bridge",
            "claude-code",
            new AgentAcpConfig(Executable: "bridge", Mode: AgentAcpLaunchMode.Command));
        Assert.True(command.CanLaunch);
    }

    private static EffectiveAgentConfig Config(
        string id,
        string adapterId,
        AgentAcpConfig acp) =>
        new(
            Id: id,
            Enabled: true,
            Transport: AgentTransport.Acp,
            Fallback: AgentTransport.Command,
            Priority: 0,
            Capabilities: AgentCapabilityProfile.Default,
            Acp: acp,
            Sdk: null,
            CommandClaim: true,
            SupportedTransports: [AgentTransport.Command, AgentTransport.Acp],
            Sources: new Dictionary<string, AgentConfigSource>(),
            AdapterId: adapterId);

    private static string Read(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(AgentAcpLaunchSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
