using System.Threading.Channels;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Capastrum.Acp;
using Capastrum.Acp.ClaudeCode;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// Starts a configured agent for a stage execution, streams its output into the execution log and
/// classifies how the turn ended.
/// </summary>
/// <remarks>
/// The agent's own <see cref="AgentAcpConfig.Environment"/> is passed to the process, which is what makes
/// instances of one adapter different agents: the same Claude Code can run on its subscription, against a
/// DeepSeek endpoint or a local model by carrying a different environment. A native Claude Code instance
/// runs through the Capastrum action, with no ACP client and no bridge executable; the npm adapter and a
/// configuration written as a command keep the ACP transport they were saved with. The runner never
/// completes a stage and never hands off; it reports the outcome to the caller, which owns those decisions.
/// </remarks>
public sealed class AgentProcessRunner(
    IAcpClientFactory clients,
    IClaudeCodeAction claude,
    IAgentMcpEndpoint mcpEndpoints,
    IExecutionLogStore logs,
    IProjectCatalog projects,
    IEnumerable<IAgentAdapter> adapters,
    AgentLaunchRegistry launches) : IAgentProcessRunner
{
    private const int RecentTextCapacity = 20;

    /// <inheritdoc />
    public ValueTask<AgentRunHandle> StartAsync(
        AgentRunRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Agent.CanLaunch)
        {
            throw new InvalidOperationException(
                $"Agent '{request.Agent.Id}' has no launch configured, so Aiko cannot start it.");
        }

        if (!launches.TryBegin(request.ExecutionId, out var cancellation))
        {
            throw new InvalidOperationException(
                $"Execution '{request.ExecutionId}' already has a running agent.");
        }

        var completion = RunCoreAsync(request, cancellation.Token);
        _ = completion.ContinueWith(
            _ => launches.End(request.ExecutionId),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return ValueTask.FromResult(new AgentRunHandle(request.ExecutionId, completion));
    }

    /// <inheritdoc />
    public ValueTask StopAsync(
        string executionId,
        string reason,
        CancellationToken cancellationToken)
    {
        // The reason is recorded by the launch service on the attempt; the runner only ends the process.
        launches.Cancel(executionId);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public bool IsRunning(string executionId) => launches.IsRunning(executionId);

    private async Task<AgentRunResult> RunCoreAsync(
        AgentRunRequest request,
        CancellationToken cancellationToken)
    {
        var acp = request.Agent.Acp!;
        var mode = AgentAcpLaunch.ModeOf(acp);
        var project = await projects.FindAsync(request.ProjectId, cancellationToken);
        if (project is null)
        {
            return new AgentRunResult(
                AgentAttemptState.Failed,
                null,
                $"Unknown project '{request.ProjectId}'.",
                null);
        }

        var root = Path.GetFullPath(request.WorkspaceRoot);
        var recent = new Queue<string>();
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true
        });
        var writer = WriteLogAsync(channel.Reader, project.Id, request.ExecutionId, cancellationToken);
        AgentMcpEndpoint? endpoint = null;

        try
        {
            endpoint = await mcpEndpoints.GetAsync(
                project.Id,
                request.ExecutionId,
                cancellationToken);

            return mode == AgentAcpLaunchMode.Native
                ? await RunNativeAsync(
                    request, acp, root, endpoint, recent, channel, cancellationToken)
                : await RunAcpAsync(
                    request, acp, root, endpoint, recent, channel, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AgentRunResult(
                AgentAttemptState.Cancelled,
                null,
                "Stopped by the user.",
                null);
        }
        catch (Exception exception)
        {
            return new AgentRunResult(
                AgentAttemptState.Failed,
                null,
                exception.Message,
                null);
        }
        finally
        {
            channel.Writer.TryComplete();
            try
            {
                await writer;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The stream ended with the run; the lines already written stay in the log.
            }

            if (endpoint is not null)
            {
                try
                {
                    await mcpEndpoints.RevokeAsync(endpoint, CancellationToken.None);
                }
                catch
                {
                    // The scoped token expires by itself; the run's result is what matters.
                }
            }
        }
    }

    private async Task<AgentRunResult> RunAcpAsync(
        AgentRunRequest request,
        AgentAcpConfig acp,
        string root,
        AgentMcpEndpoint endpoint,
        Queue<string> recent,
        Channel<string> channel,
        CancellationToken cancellationToken)
    {
        var outcome = await AcpAgentSessionRunner.RunAsync(
            clients,
            new AcpLaunchOptions(
                acp.Executable!,
                acp.Args ?? [],
                root,
                acp.Environment,
                text => Record(text, recent, channel),
                (path, token) => AcpWorkspaceFiles.ReadAsync(root, path, token),
                (path, content, token) => AcpWorkspaceFiles.WriteAsync(root, path, content, token),
                (permission, _) =>
                {
                    var decision = AgentPermissionPolicy.Decide(root, permission.Command);
                    return ValueTask.FromResult(decision);
                }),
            [AikoMcpServer.ForAcp(endpoint)],
            request.Prompt,
            onSessionStarted: null,
            cancellationToken);

        var state = outcome.Succeeded
            ? AgentAttemptState.Completed
            : await ClassifyAsync(request.Agent, Snapshot(recent), cancellationToken);
        return new AgentRunResult(
            state,
            outcome.Succeeded ? 0 : 1,
            outcome.Succeeded
                ? LastText(recent)
                : $"ACP stopped with {outcome.StopReason}.",
            outcome.SessionId);
    }

    private async Task<AgentRunResult> RunNativeAsync(
        AgentRunRequest request,
        AgentAcpConfig acp,
        string root,
        AgentMcpEndpoint endpoint,
        Queue<string> recent,
        Channel<string> channel,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (acp.TurnTimeoutMinutes > 0)
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(acp.TurnTimeoutMinutes));
        }

        IClaudeCodeRun run;
        try
        {
            run = await claude.StartAsync(
                new ClaudeCodeRunRequest
                {
                    Prompt = request.Prompt,
                    WorkingDirectory = root,
                    Executable = AgentAcpLaunch.NativeExecutable,
                    Environment = acp.Environment,
                    McpServers = [AikoMcpServer.ForClaudeCode(endpoint)],
                    OnPermission = (permission, _) =>
                        ValueTask.FromResult(AgentPermissionPolicy.DecideTool(root, permission)),
                    OnStderr = line => Record(line, recent, channel),
                },
                timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return new AgentRunResult(
                cancellationToken.IsCancellationRequested
                    ? AgentAttemptState.Cancelled
                    : AgentAttemptState.Failed,
                null,
                cancellationToken.IsCancellationRequested
                    ? "Stopped by the user."
                    : $"Claude Code did not start within {acp.TurnTimeoutMinutes} minutes.",
                null);
        }
        catch (Exception exception)
        {
            return new AgentRunResult(
                AgentAttemptState.Failed,
                null,
                "Claude Code could not be started. Check that the claude CLI is installed and on PATH. "
                + exception.Message,
                null);
        }

        var reading = ReadNativeUpdatesAsync(run, recent, channel, timeout.Token);

        try
        {
            using var registration = timeout.Token.Register(static state =>
            {
                var running = (IClaudeCodeRun)state!;
                _ = running.CancelAsync();
            }, run);

            var result = await run.Completion.WaitAsync(timeout.Token);
            await reading;
            return await MapNativeResultAsync(request.Agent, result, recent, cancellationToken);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            await StopNativeAsync(run, reading);
            return new AgentRunResult(
                cancellationToken.IsCancellationRequested
                    ? AgentAttemptState.Cancelled
                    : AgentAttemptState.Failed,
                null,
                cancellationToken.IsCancellationRequested
                    ? "Stopped by the user."
                    : $"Claude Code did not finish within {acp.TurnTimeoutMinutes} minutes.",
                run.SessionId);
        }
        finally
        {
            await run.DisposeAsync();
        }
    }

    private async Task<AgentRunResult> MapNativeResultAsync(
        EffectiveAgentConfig agent,
        ClaudeCodeRunResult result,
        Queue<string> recent,
        CancellationToken cancellationToken)
    {
        if (result.Succeeded)
        {
            return new AgentRunResult(
                AgentAttemptState.Completed,
                0,
                result.Text ?? LastText(recent),
                result.SessionId);
        }

        if (IsCancelled(result.StopReason))
        {
            return new AgentRunResult(
                AgentAttemptState.Cancelled,
                null,
                "Stopped by the user.",
                result.SessionId);
        }

        var text = Snapshot(recent);
        foreach (var detail in new[] { result.Error, result.Text })
        {
            if (!string.IsNullOrWhiteSpace(detail))
            {
                text = text.Length == 0 ? detail : text + "\n" + detail;
            }
        }

        var state = await ClassifyAsync(agent, text, cancellationToken);
        return new AgentRunResult(
            state,
            1,
            result.Error ?? result.Text ?? $"Claude Code stopped with {result.StopReason ?? "an error"}.",
            result.SessionId);
    }

    private async Task WriteLogAsync(
        ChannelReader<string> reader,
        string projectId,
        string executionId,
        CancellationToken cancellationToken)
    {
        await foreach (var text in reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                await logs.AppendAsync(projectId, executionId, "stdout", text, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // A log line that could not be stored must not end the agent's turn.
            }
        }
    }

    private async ValueTask<AgentAttemptState> ClassifyAsync(
        EffectiveAgentConfig agent,
        string text,
        CancellationToken cancellationToken)
    {
        var adapterId = agent.AdapterId ?? agent.Id;
        var adapter = adapters.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, adapterId));
        if (adapter is null)
        {
            return AgentAttemptState.Failed;
        }

        var state = await adapter.ClassifyExitAsync(1, text, cancellationToken);
        // Only a confidently recognised rate limit earns a handoff; every other non-zero exit stays a failure.
        return state is AgentAttemptState.RateLimited
            ? AgentAttemptState.RateLimited
            : AgentAttemptState.Failed;
    }

    private static async Task ReadNativeUpdatesAsync(
        IClaudeCodeRun run,
        Queue<string> recent,
        Channel<string> channel,
        CancellationToken cancellationToken)
    {
        await foreach (var update in run.Updates.ReadAllAsync(cancellationToken))
        {
            switch (update)
            {
                case ClaudeCodeTextUpdate { Text.Length: > 0 } text:
                    Record(text.Text, recent, channel);
                    break;
                case ClaudeCodeErrorUpdate { Message.Length: > 0 } error:
                    Record(error.Message, recent, channel);
                    break;
            }
        }
    }

    private static async Task StopNativeAsync(IClaudeCodeRun run, Task reading)
    {
        try
        {
            await run.CancelAsync();
            // The interrupt is sent; give the CLI a moment to answer before disposing the run, which
            // stops it anyway.
            await run.Completion.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        catch
        {
            // The CLI did not answer; disposing the run below is what ends it.
        }

        try
        {
            await reading;
        }
        catch
        {
            // The stream ended with the cancellation; the lines already written stay in the log.
        }
    }

    private static void Record(string text, Queue<string> recent, Channel<string> channel)
    {
        lock (recent)
        {
            if (recent.Count == RecentTextCapacity)
            {
                recent.Dequeue();
            }

            recent.Enqueue(text);
        }

        channel.Writer.TryWrite(text);
    }

    private static string Snapshot(Queue<string> recent)
    {
        lock (recent)
        {
            return string.Join('\n', recent);
        }
    }

    private static string? LastText(Queue<string> recent)
    {
        lock (recent)
        {
            return recent.Count == 0 ? null : recent.Last();
        }
    }

    private static bool IsCancelled(string? stopReason) =>
        string.Equals(stopReason, "cancelled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stopReason, "interrupted", StringComparison.OrdinalIgnoreCase);
}
