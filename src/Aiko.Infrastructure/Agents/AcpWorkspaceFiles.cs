namespace Aiko.Infrastructure.Agents;

/// <summary>
/// The file access an ACP agent gets: reads and writes that resolve inside the workspace and nothing
/// outside it. The workspace root is the execution's own directory, so a worktree is confined to itself.
/// </summary>
internal static class AcpWorkspaceFiles
{
    /// <summary>Reads a file the agent asked for; null when it does not exist.</summary>
    public static async ValueTask<string?> ReadAsync(
        string root,
        string path,
        CancellationToken cancellationToken)
    {
        var full = Confine(root, path);
        return File.Exists(full)
            ? await File.ReadAllTextAsync(full, cancellationToken)
            : null;
    }

    /// <summary>Writes a file the agent asked for.</summary>
    public static async ValueTask WriteAsync(
        string root,
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var full = Confine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content, cancellationToken);
    }

    /// <summary>Resolves a relative path and refuses one that leaves the workspace.</summary>
    public static string Confine(string root, string path)
    {
        var full = Path.GetFullPath(path, root);
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"ACP file access outside the workspace is not allowed: {path}");
        }

        return full;
    }
}
