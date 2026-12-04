using System.Threading.Channels;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Capastrum.Acp;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// Starts a configured ACP agent for a stage execution, streams its output into the execution log and
/// classifies how the turn ended.
/// </summary>
/// <remarks>
/// The agent's own <see cref="AgentAcpConfig.Environment"/> is passed to the process, which is what makes
/// instances of one adapter different agents: the same Claude Code can run on its subscription, against a
/// DeepSeek endpoint or a local model by carrying a different environment. The runner never completes a
/// stage and never hands off; it reports the outcome to the caller, which owns those decisions.
/// </remarks>
public sealed class AcpAgentProcessRunner(
    IAcpClientFactory clients,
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
        if (request.Agent.Acp?.Executable is not { Length: > 0 })
        {
            throw new InvalidOperationException(
                $"Agent '{request.Agent.Id}' has no ACP executable configured, so Aiko cannot start it.");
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

            var outcome = await AcpAgentSessionRunner.RunAsync(
                clients,
                new AcpLaunchOptions(
                    acp.Executable!,
                    acp.Args ?? [],
                    root,
                    acp.Environment,
                    text =>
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
                    },
                    (path, token) => AcpWorkspaceFiles.ReadAsync(root, path, token),
                    (path, content, token) => AcpWorkspaceFiles.WriteAsync(root, path, content, token),
                    (permission, _) =>
                    {
                        var decision = AgentPermissionPolicy.Decide(root, permission.Command);
                        return ValueTask.FromResult(decision);
                    }),
                [AcpAikoServer.From(endpoint)],
                request.Prompt,
                onSessionStarted: null,
                cancellationToken);

            var state = outcome.Succeeded
                ? AgentAttemptState.Completed
                : await ClassifyAsync(request.Agent, recent, cancellationToken);
            return new AgentRunResult(
                state,
                outcome.Succeeded ? 0 : 1,
                outcome.Succeeded
                    ? LastText(recent)
                    : $"ACP stopped with {outcome.StopReason}.",
                outcome.SessionId);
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
        Queue<string> recent,
        CancellationToken cancellationToken)
    {
        var adapterId = agent.AdapterId ?? agent.Id;
        var adapter = adapters.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, adapterId));
        if (adapter is null)
        {
            return AgentAttemptState.Failed;
        }

        string text;
        lock (recent)
        {
            text = string.Join('\n', recent);
        }

        var state = await adapter.ClassifyExitAsync(1, text, cancellationToken);
        // Only a confidently recognised rate limit earns a handoff; every other non-zero exit stays a failure.
        return state is AgentAttemptState.RateLimited
            ? AgentAttemptState.RateLimited
            : AgentAttemptState.Failed;
    }

    private static string? LastText(Queue<string> recent)
    {
        lock (recent)
        {
            return recent.Count == 0 ? null : recent.Last();
        }
    }
}
