using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// The documentation of the launch slice covers what the code does - the three launch modes, the live
/// execution log, the worktree workspace and starting a card in a linked project - and both languages
/// state the same thing.
/// </summary>
public sealed class LaunchDocsSpecs
{
    [Theory]
    [InlineData(
        "README.md",
        new[]
        {
            "launch mode",
            "aiko_start_linked_stage",
            "worktree"
        })]
    [InlineData(
        "README.ru.md",
        new[]
        {
            "режим запуска",
            "aiko_start_linked_stage",
            "worktree"
        })]
    [InlineData(
        "docs/en/user-guide.md",
        new[]
        {
            "## Launching a stage",
            "`manualConfirm`",
            "`automatic`",
            "worktree",
            "aiko_start_linked_stage",
            "live log"
        })]
    [InlineData(
        "docs/ru/user-guide.md",
        new[]
        {
            "### Запуск этапа",
            "`manualConfirm`",
            "`automatic`",
            "worktree",
            "aiko_start_linked_stage",
            "живой лог"
        })]
    [InlineData(
        "docs/en/technical-specification.md",
        new[]
        {
            "### 12.0 Agent launch and automatic handoff",
            "`manualConfirm`",
            "worktree",
            "execution.log"
        })]
    [InlineData(
        "docs/ru/technical-specification.md",
        new[]
        {
            "### 12.0 Запуск агента и автоматический handoff",
            "`manualConfirm`",
            "worktree",
            "execution.log"
        })]
    [InlineData(
        "docs/en/agent-integration.md",
        new[]
        {
            "### Launching a stage",
            "### Starting work in a linked project",
            "aiko_start_linked_stage",
            "launch mode"
        })]
    [InlineData(
        "docs/ru/agent-integration.md",
        new[]
        {
            "### Запуск этапа",
            "### Запуск работы в связанном проекте",
            "aiko_start_linked_stage",
            "режим запуска"
        })]
    public void The_launch_documentation_covers_the_implemented_slice(string path, string[] markers)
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
            Path.GetDirectoryName(typeof(LaunchDocsSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
