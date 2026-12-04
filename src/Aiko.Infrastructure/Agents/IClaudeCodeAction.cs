using System.Threading.Channels;
using Capastrum.Acp.ClaudeCode;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// The Capastrum action Aiko calls to run Claude Code natively. The seam exists so the runner can be
/// exercised without starting a real CLI; the implementation only forwards to <see cref="ClaudeCodeRunner"/>.
/// </summary>
public interface IClaudeCodeAction
{
    /// <summary>Checks that the Claude Code CLI starts and reports its version.</summary>
    /// <param name="executable">The executable to probe.</param>
    /// <param name="cancellationToken">Cancels the probe.</param>
    Task<ClaudeCodeAvailability> ProbeAsync(string executable, CancellationToken cancellationToken);

    /// <summary>Starts one native run; the answer arrives while the run continues in the background.</summary>
    /// <param name="request">Prompt, workspace, environment, MCP servers and permission callback.</param>
    /// <param name="cancellationToken">Cancels starting the run.</param>
    Task<IClaudeCodeRun> StartAsync(
        ClaudeCodeRunRequest request,
        CancellationToken cancellationToken);
}

/// <summary>One running native Claude Code turn.</summary>
public interface IClaudeCodeRun : IAsyncDisposable
{
    /// <summary>The session identifier passed to Claude Code.</summary>
    string SessionId { get; }

    /// <summary>The updates the run streams, in order.</summary>
    ChannelReader<ClaudeCodeUpdate> Updates { get; }

    /// <summary>Completes when the run ends.</summary>
    Task<ClaudeCodeRunResult> Completion { get; }

    /// <summary>Asks Claude Code to stop the current turn.</summary>
    ValueTask CancelAsync();
}

/// <summary>The Capastrum implementation of the native action.</summary>
public sealed class CapastrumClaudeCodeAction : IClaudeCodeAction
{
    /// <inheritdoc />
    public Task<ClaudeCodeAvailability> ProbeAsync(
        string executable,
        CancellationToken cancellationToken) =>
        ClaudeCodeRunner.ProbeAsync(executable, cancellationToken);

    /// <inheritdoc />
    public async Task<IClaudeCodeRun> StartAsync(
        ClaudeCodeRunRequest request,
        CancellationToken cancellationToken) =>
        new CapastrumClaudeCodeRun(
            await ClaudeCodeRunner.StartAsync(request, cancellationToken).ConfigureAwait(false));
}

internal sealed class CapastrumClaudeCodeRun(ClaudeCodeRun run) : IClaudeCodeRun
{
    public string SessionId => run.SessionId;

    public ChannelReader<ClaudeCodeUpdate> Updates => run.Updates;

    public Task<ClaudeCodeRunResult> Completion => run.Completion;

    public ValueTask CancelAsync() => run.CancelAsync();

    public ValueTask DisposeAsync() => run.DisposeAsync();
}
