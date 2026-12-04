using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Capastrum.Acp;
using Capastrum.Acp.Protocol;

namespace Aiko.Infrastructure.Agents;

/// <summary>Delivers a command by starting an ACP session and sending it the stage prompt.</summary>
public sealed class CapastrumAcpAgentTransport(
    IProjectCatalog projects,
    IAgentMcpEndpoint mcpEndpoints,
    IAgentDeliveryStore deliveries,
    IAcpClientFactory clients) : IAgentTransport
{
    /// <inheritdoc />
    public AgentTransport Transport => AgentTransport.Acp;

    /// <inheritdoc />
    public async ValueTask<AgentTransportResult> DeliverAsync(
        AgentDeliveryContext context,
        CancellationToken cancellationToken)
    {
        var acp = context.Agent.Acp;
        if (acp?.Executable is not { Length: > 0 } executable)
        {
            return new AgentTransportResult(false, Message: "ACP executable is not configured.");
        }

        var project = await projects.FindAsync(context.ProjectId, cancellationToken);
        if (project is null)
        {
            return new AgentTransportResult(
                false,
                Message: $"Unknown project '{context.ProjectId}'.");
        }

        var endpoint = await mcpEndpoints.GetAsync(
            project.Id,
            context.Delivery.Id,
            cancellationToken);
        var root = Path.GetFullPath(project.RootPath);
        var updates = new List<string>();
        var permissions = new List<string>();
        string? sessionId = null;

        try
        {
            var outcome = await AcpAgentSessionRunner.RunAsync(
                clients,
                new AcpLaunchOptions(
                    executable,
                    acp.Args ?? [],
                    root,
                    acp.Environment,
                    text => AddBounded(updates, text, 200),
                    (path, token) => AcpWorkspaceFiles.ReadAsync(root, path, token),
                    (path, content, token) => AcpWorkspaceFiles.WriteAsync(root, path, content, token),
                    (request, _) =>
                    {
                        var decision = AgentPermissionPolicy.Decide(root, request.Command);
                        AddBounded(
                            permissions,
                            $"{(ReferenceEquals(decision, ConfirmationResult.Denied) ? "denied" : "allowed")}: " +
                            $"{request.Title ?? request.ToolName ?? "tool"}",
                            50);
                        return ValueTask.FromResult(decision);
                    }),
                [AikoMcpServer.ForAcp(endpoint)],
                BuildPrompt(context),
                async (startedSessionId, token) =>
                {
                    sessionId = startedSessionId;
                    await deliveries.UpdateAsync(
                        context.ProjectId,
                        context.Delivery with
                        {
                            SessionId = startedSessionId,
                            State = AgentDeliveryState.Running,
                            StartedAtUtc = context.Delivery.StartedAtUtc ?? DateTimeOffset.UtcNow
                        },
                        token);
                },
                cancellationToken);

            var succeeded = outcome.Succeeded;
            var message = succeeded
                ? LastText(updates)
                : $"ACP stopped with {outcome.StopReason}.";
            var permissionText = LastText(permissions);
            if (permissionText is { Length: > 0 })
            {
                message = string.IsNullOrEmpty(message)
                    ? permissionText
                    : $"{message} ({permissionText})";
            }

            return new AgentTransportResult(succeeded, outcome.SessionId, message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new AgentTransportResult(false, sessionId, exception.Message);
        }
        finally
        {
            await RevokeAsync(mcpEndpoints, endpoint);
        }
    }

    private static void AddBounded(List<string> values, string text, int capacity)
    {
        lock (values)
        {
            if (values.Count < capacity)
            {
                values.Add(text);
            }
            else
            {
                values[^1] = text;
            }
        }
    }

    private static async ValueTask RevokeAsync(
        IAgentMcpEndpoint mcpEndpoints,
        AgentMcpEndpoint endpoint)
    {
        try
        {
            await mcpEndpoints.RevokeAsync(endpoint, CancellationToken.None);
        }
        catch
        {
            // A token that outlives the attempt is expired by its own lifetime; the result is what matters.
        }
    }

    private static string BuildPrompt(AgentDeliveryContext context)
    {
        var command = context.Command;
        var about = command.CardId is { Length: > 0 } card
            ? $"card {card}"
            : "the project";
        var stage = command.StageId is { Length: > 0 } stageId
            ? $" and stage {stageId}"
            : string.Empty;
        var text = command.Text is { Length: > 0 } reason
            ? $" The command says: {reason}"
            : string.Empty;
        return $"Aiko command {command.Id}: {command.Action} for {about}{stage}. " +
               "Carry it out through Aiko's MCP tools (aiko_start_stage, aiko_report_progress, " +
               "aiko_save_card_artifact, aiko_complete_stage, aiko_add_comment) and report the " +
               "result in Aiko." + text;
    }

    private static string? LastText(List<string> updates)
    {
        lock (updates)
        {
            return updates.Count == 0 ? null : updates[^1];
        }
    }
}
