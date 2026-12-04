using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// Guards the live updates of the board's stage state, the release screens and the catch-up after a
/// dropped or returning stream.
/// </summary>
public sealed class LiveProjectEventsSpecs
{
    [Fact]
    public void An_execution_change_refreshes_the_board_stage_state()
    {
        var state = Text("src", "Aiko.Pwa", "Services", "WorkspaceState.cs");
        var executionCase = Between(
            state,
            "case AikoEventTypes.ExecutionUpdated:",
            "case AikoEventTypes.ArtifactsUpdated:");
        Assert.Contains("ExecutionPulse++;", executionCase, StringComparison.Ordinal);
        Assert.Contains("ScheduleBoardReload();", executionCase, StringComparison.Ordinal);
    }

    [Fact]
    public void A_release_change_reaches_the_release_screen()
    {
        var state = Text("src", "Aiko.Pwa", "Services", "WorkspaceState.cs");
        Assert.Contains("public int ReleasePulse", state, StringComparison.Ordinal);
        Assert.Contains("case AikoEventTypes.ReleasesUpdated:", state, StringComparison.Ordinal);
        Assert.Contains("case AikoEventTypes.ReleasePlanUpdated:", state, StringComparison.Ordinal);
        Assert.Contains("ReleasePulse++;", state, StringComparison.Ordinal);

        var page = Text("src", "Aiko.Pwa", "Pages", "ReleasePage.razor");
        Assert.Contains("_releasePulse != State.ReleasePulse", page, StringComparison.Ordinal);
        Assert.Contains("await ReloadAsync();", page, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reconnect_or_a_returning_tab_catches_up_the_card_and_the_releases()
    {
        var state = Text("src", "Aiko.Pwa", "Services", "WorkspaceState.cs");
        var catchUp = Between(state, "private async Task CatchUpAsync()", "/// <summary>");
        Assert.Contains("await LoadBoardAsync();", catchUp, StringComparison.Ordinal);
        Assert.Contains("ExecutionPulse++;", catchUp, StringComparison.Ordinal);
        Assert.Contains("ReleasePulse++;", catchUp, StringComparison.Ordinal);
    }

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"'{start}' is not in the file.");
        var to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to > from, $"'{end}' does not follow '{start}'.");
        return text[from..to];
    }

    private static string Text(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(LiveProjectEventsSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
