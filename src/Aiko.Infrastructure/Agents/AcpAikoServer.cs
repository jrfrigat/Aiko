using Aiko.Application.Agents;
using Capastrum.Acp.Protocol;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// The Aiko MCP server entry an ACP session receives: the project endpoint and the scoped token issued
/// for this session.
/// </summary>
internal static class AcpAikoServer
{
    public static AcpMcpServer From(AgentMcpEndpoint endpoint) => new()
    {
        Name = "aiko",
        Type = "http",
        Url = endpoint.Url,
        Headers = endpoint.AccessToken is { Length: > 0 } token
            ? [new AcpHttpHeader { Name = "Authorization", Value = $"Bearer {token}" }]
            : null
    };
}
