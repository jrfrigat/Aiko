using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// The documentation of live updates covers what the daemon actually pushes and how a dropped stream
/// catches up, in both languages.
/// </summary>
public sealed class LiveDocsSpecs
{
    [Theory]
    [InlineData(
        "README.md",
        new[] { "Live updates", "SSE", "replays" })]
    [InlineData(
        "README.ru.md",
        new[] { "Живые обновления", "SSE", "повторяет" })]
    [InlineData(
        "docs/en/user-guide.md",
        new[] { "## Live updates", "discussion feed", "replays the events it missed", "SharedWorker" })]
    [InlineData(
        "docs/ru/user-guide.md",
        new[] { "## Живые обновления", "лента обсуждения", "повторяет пропущенные события", "SharedWorker" })]
    [InlineData(
        "docs/en/technical-specification.md",
        new[] { "`discussion.updated`", "`artifacts.updated`", "Last-Event-ID", "SharedWorker" })]
    [InlineData(
        "docs/ru/technical-specification.md",
        new[] { "`discussion.updated`", "`artifacts.updated`", "Last-Event-ID", "SharedWorker" })]
    public void The_live_update_documentation_covers_the_implemented_events(string path, string[] markers)
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), path));

        foreach (var marker in markers)
        {
            Assert.Contains(marker, text, StringComparison.Ordinal);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(LiveDocsSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
