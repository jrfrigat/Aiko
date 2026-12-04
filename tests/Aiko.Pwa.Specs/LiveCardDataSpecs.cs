using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// Guards the live updates of a card's own data - its discussion and, from the same wiring, its artifacts:
/// the store announces the change and an open card re-reads what it shows.
/// </summary>
public sealed class LiveCardDataSpecs
{
    [Fact]
    public void A_new_note_is_announced_and_reaches_the_open_card()
    {
        // The event exists and names the card rather than the note: the screen re-reads the discussion.
        var types = Text("src", "Aiko.Application", "Contracts", "AikoEvent.cs");
        Assert.Contains("DiscussionUpdated = \"discussion.updated\"", types, StringComparison.Ordinal);

        // The store announces the note after writing it.
        var store = Text("src", "Aiko.Infrastructure", "Discussion", "FileCardDiscussionStore.cs");
        Assert.Contains("AikoEventTypes.DiscussionUpdated", store, StringComparison.Ordinal);
        Assert.Contains("PublishUpdatedAsync", store, StringComparison.Ordinal);

        // The workspace turns the event into the pulse the card page already follows, and the card page's
        // history read includes the discussion.
        var state = Text("src", "Aiko.Pwa", "Services", "WorkspaceState.cs");
        Assert.Contains("case AikoEventTypes.DiscussionUpdated:", state, StringComparison.Ordinal);
        Assert.Contains("ExecutionPulse++;", state, StringComparison.Ordinal);

        var card = Text("src", "Aiko.Pwa", "Pages", "CardInspector.razor");
        Assert.Contains("await LoadDiscussionAsync();", card, StringComparison.Ordinal);
    }

    private static string Text(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(LiveCardDataSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
