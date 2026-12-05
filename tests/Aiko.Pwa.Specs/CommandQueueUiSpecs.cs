using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// Guards the card's command panel against the defect review found in TASK-70.
/// </summary>
/// <remarks>
/// The bug this pins: the panel was wired to the open half of the queue, so a command an agent had finished
/// vanished from the card - with the message saying what it did or why it could not. A request that failed
/// then looked exactly like one that was never placed, which is the opposite of what the card asks for
/// ("the execution and the error are reflected on the card"). The client reads the whole queue, the panel
/// draws what is still outstanding, and the closed command keeps its message in the Runs tab.
/// </remarks>
public sealed class CommandQueueUiSpecs
{
    [Fact]
    public void The_client_reads_the_whole_queue_and_not_only_its_open_half()
    {
        var text = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Services", "WorkspaceState.cs"));

        Assert.Contains("commands?state=all", text, StringComparison.Ordinal);
        Assert.DoesNotContain("commands?state=open", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_card_draws_a_closed_command_with_what_the_agent_reported()
    {
        var text = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The card reads its own commands and splits them: the panel asks for work, the Runs tab keeps the
        // history. Both halves stay in the markup, so a failed request never disappears.
        Assert.Contains("private IReadOnlyList<CardCommand> CardCommands", text, StringComparison.Ordinal);
        Assert.Contains("private IReadOnlyList<CardCommand> OpenCardCommands", text, StringComparison.Ordinal);
        Assert.Contains("private IReadOnlyList<CardCommand> ClosedCardCommands", text, StringComparison.Ordinal);
        Assert.Contains("command.IsOpen", text, StringComparison.Ordinal);

        // Every state a command can be in has words, including the finished ones.
        foreach (var key in new[]
                 {
                     "CommandWaiting", "CommandTaken", "CommandDone", "CommandRefused", "CommandWithdrawn"
                 })
        {
            Assert.Contains($"Loc.Get(\"{key}\")", text, StringComparison.Ordinal);
        }

        // The panel that places a command no longer prints the agent's report ...
        var panel = text.IndexOf("Loc.Get(\"CommandsTitle\")", StringComparison.Ordinal);
        var panelEnd = text.IndexOf("</FlarePaper>", panel, StringComparison.Ordinal);
        Assert.True(panel >= 0 && panelEnd > panel, "The command panel should stay in the markup.");
        Assert.DoesNotContain("entry.Message", text[panel..panelEnd], StringComparison.Ordinal);

        // ... it is drawn with the runs, which is where a person looks for what happened.
        var runs = text.IndexOf("<FlareTab Label=\"@RunsTabLabel\">", StringComparison.Ordinal);
        var runsEnd = text.IndexOf("</FlareTab>", runs, StringComparison.Ordinal);
        Assert.True(runs >= 0 && runsEnd > runs, "The Runs tab should stay in the markup.");
        Assert.Contains("entry.Message", text[runs..runsEnd], StringComparison.Ordinal);
    }

    [Fact]
    public void The_board_asks_for_a_pass_and_reads_its_state_from_the_queue()
    {
        var text = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Pages", "BoardView.razor"));

        // The button places the one action that names no card, so the request is about the project.
        Assert.Contains(
            "new PlaceCommandRequest(null, CardCommandAction.RunBoard)",
            text,
            StringComparison.Ordinal);

        // What became of the pass is read from the queue and not remembered here: one source, and the only
        // one that knows whether an agent has taken it.
        Assert.Contains("State.Commands", text, StringComparison.Ordinal);
        Assert.Contains("BoardCommand", text, StringComparison.Ordinal);

        // Every state the pass can be in has words, and the button has a name.
        foreach (var key in new[]
                 {
                     "RunBoard", "CommandWaiting", "CommandTaken", "CommandDone", "CommandRefused",
                     "CommandWithdrawn"
                 })
        {
            Assert.Contains($"Loc.Get(\"{key}\")", text, StringComparison.Ordinal);
        }
    }

    /// <summary>Walks up from this assembly to the solution file, as the other specs do.</summary>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(CommandQueueUiSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
