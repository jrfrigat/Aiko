using Capastrum.Acp;
using Capastrum.Acp.Protocol;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// Runs one ACP turn: starts the client, opens a session with the given MCP servers, sends the prompt and
/// closes the session. Command delivery and execution launch share it so the protocol lifetime is written
/// once.
/// </summary>
internal static class AcpAgentSessionRunner
{
    /// <summary>
    /// Runs one turn and reports how it ended. The client is disposed on every path; the session is
    /// closed when it was opened, including when the prompt is cancelled.
    /// </summary>
    /// <param name="clients">Factory that starts the ACP client.</param>
    /// <param name="options">Executable, workspace, environment and callbacks of the session.</param>
    /// <param name="mcpServers">MCP servers the session is opened with.</param>
    /// <param name="prompt">Prompt sent after the session is opened.</param>
    /// <param name="onSessionStarted">Called with the session id before the prompt is sent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<AcpSessionOutcome> RunAsync(
        IAcpClientFactory clients,
        AcpLaunchOptions options,
        IReadOnlyList<AcpMcpServer> mcpServers,
        string prompt,
        Func<string, CancellationToken, ValueTask>? onSessionStarted,
        CancellationToken cancellationToken)
    {
        await using var client = await clients.StartAsync(options, cancellationToken);
        var sessionId = await client.NewSessionAsync(mcpServers, cancellationToken);
        if (onSessionStarted is not null)
        {
            await onSessionStarted(sessionId, cancellationToken);
        }

        try
        {
            var response = await client.SendPromptAsync(sessionId, prompt, cancellationToken);
            return new AcpSessionOutcome(
                sessionId,
                response.StopReason,
                response.StopReason is AcpStopReason.EndTurn);
        }
        finally
        {
            try
            {
                await client.CloseSessionAsync(sessionId, CancellationToken.None);
            }
            catch
            {
                // The session is already gone; the turn's own outcome is what matters.
            }
        }
    }
}

/// <summary>How one ACP turn ended.</summary>
/// <param name="SessionId">Session the turn ran in.</param>
/// <param name="StopReason">Why the agent stopped.</param>
/// <param name="Succeeded">Whether the stop reason is a normal end of turn.</param>
internal sealed record AcpSessionOutcome(
    string SessionId,
    AcpStopReason StopReason,
    bool Succeeded);
