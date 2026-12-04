using System.Text.Json;
using Capastrum.Acp;
using Capastrum.Acp.ClaudeCode;

namespace Aiko.Infrastructure.Agents;

/// <summary>
/// Decides an ACP permission request by confining its paths to the project root. The request carries a
/// terminal command rather than a structured path, so the decision is deliberately conservative: a token
/// that looks like a path outside the root is denied.
/// </summary>
public static class AgentPermissionPolicy
{
    /// <summary>Allows work inside the project and denies a path that leaves it.</summary>
    public static ConfirmationResult Decide(string projectRoot, string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return ConfirmationResult.Allowed;
        }

        foreach (var token in command.Split(
                     [' ', '\t', '\r', '\n', '='],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = token.Trim('"', '\'');
            if (candidate.Length == 0 ||
                (!candidate.Contains("..", StringComparison.Ordinal) &&
                 !Path.IsPathRooted(candidate)))
            {
                continue;
            }

            try
            {
                var full = Path.GetFullPath(candidate, projectRoot);
                if (!IsInside(full, projectRoot))
                {
                    return ConfirmationResult.Denied;
                }
            }
            catch
            {
                return ConfirmationResult.Denied;
            }
        }

        return ConfirmationResult.Allowed;
    }

    /// <summary>
    /// Decides a native Claude Code permission request. The policy is the one the ACP path uses: a Bash
    /// command is allowed only when every path it names stays inside the project; other tools carry no
    /// terminal command, so, as on the ACP path, they are allowed.
    /// </summary>
    /// <param name="projectRoot">The project root the agent works in.</param>
    /// <param name="request">The tool call Claude Code asks about.</param>
    /// <returns>True when the call may run.</returns>
    public static bool DecideTool(string projectRoot, ClaudeCodePermissionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!StringComparer.OrdinalIgnoreCase.Equals(request.ToolName, "Bash") ||
            request.Input.ValueKind != JsonValueKind.Object ||
            !request.Input.TryGetProperty("command", out var command) ||
            command.ValueKind != JsonValueKind.String)
        {
            return true;
        }

        return ReferenceEquals(
            Decide(projectRoot, command.GetString()),
            ConfirmationResult.Allowed);
    }

    private static bool IsInside(string path, string root)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return string.Equals(path, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(
                   normalizedRoot + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }
}
