using Aiko.Application.Agents;
using Capastrum.Acp.ClaudeCode;
using Capastrum.Acp.Protocol;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// The Aiko MCP server entry an agent session receives: the project endpoint and the scoped token issued
/// for this session, in the shape the chosen transport expects.
/// </summary>
internal static class AikoMcpServer
{
    /// <summary>The entry an ACP session is opened with.</summary>
    /// <param name="endpoint">The endpoint and scoped token issued for the execution.</param>
    public static AcpMcpServer ForAcp(AgentMcpEndpoint endpoint) => new()
    {
        Name = "aiko",
        Type = "http",
        Url = endpoint.Url,
        Headers = Authorization(endpoint) is { Length: > 0 } token
            ? [new AcpHttpHeader { Name = "Authorization", Value = token }]
            : null
    };

    /// <summary>The entry a native Claude Code run receives.</summary>
    /// <param name="endpoint">The endpoint and scoped token issued for the execution.</param>
    public static ClaudeCodeMcpServer ForClaudeCode(AgentMcpEndpoint endpoint) => new()
    {
        Name = "aiko",
        Type = "http",
        Url = endpoint.Url,
        Headers = Authorization(endpoint) is { Length: > 0 } token
            ? [new ClaudeCodeMcpHeader("Authorization", token)]
            : null
    };

    private static string? Authorization(AgentMcpEndpoint endpoint) =>
        endpoint.AccessToken is { Length: > 0 } token ? $"Bearer {token}" : null;
}
