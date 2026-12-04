using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// The quick search answers while a person types: the panel and its matches follow the field, Enter
/// opens the first match, and Escape closes the panel without losing the field (TASK-451).
/// </summary>
public sealed class QuickSearchSpecs
{
    [Fact]
    public void The_search_field_updates_on_every_keystroke()
    {
        var layout = Read("src", "Aiko.Pwa", "Layout", "MainLayout.razor");

        // FlareTextField is commit-only by default: without Immediate the value reaches the page on change
        // or blur, so the panel appeared only after Tab. The field is the one input the quick search reads.
        Assert.Contains("Immediate=\"true\"", layout, StringComparison.Ordinal);

        // And that update is what opens the panel and decides whether it stays open.
        Assert.Contains("_query = value;", layout, StringComparison.Ordinal);
        Assert.Contains("_searchOpen = !string.IsNullOrWhiteSpace(value);", layout, StringComparison.Ordinal);
    }

    [Fact]
    public void The_results_use_the_non_modal_popup()
    {
        var layout = Read("src", "Aiko.Pwa", "Layout", "MainLayout.razor");

        // FlarePopover traps focus in its panel when it opens, which moved the caret into the first result
        // after the first keystroke. FlarePopup is the anchored panel without that trap, so typing and the
        // matches can share the same focus.
        Assert.Contains("<FlarePopup Open=\"@_searchOpen\"", layout, StringComparison.Ordinal);
        Assert.Contains("Anchor=\"_searchAnchor\"", layout, StringComparison.Ordinal);
        Assert.Contains("DismissRoot=\"_searchAnchor\"", layout, StringComparison.Ordinal);
        Assert.Contains("OnDismiss=\"CloseSearch\"", layout, StringComparison.Ordinal);
        Assert.Contains("Class=\"flare-listbox\"", layout, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_opens_the_first_match_and_the_rows_stay_buttons()
    {
        var layout = Read("src", "Aiko.Pwa", "Layout", "MainLayout.razor");

        Assert.Contains("var match = QuickMatches.FirstOrDefault();", layout, StringComparison.Ordinal);
        Assert.Contains("OpenCard(match);", layout, StringComparison.Ordinal);

        // Every result is a real button, so the keyboard can reach the matches other than the first.
        Assert.Contains("<button type=\"button\" class=\"aiko-menu-item\"", layout, StringComparison.Ordinal);
    }

    [Fact]
    public void Dismissing_closes_the_panel_and_clears_the_query()
    {
        var layout = Read("src", "Aiko.Pwa", "Layout", "MainLayout.razor");

        // Escape and a click outside reach the page through FlarePopup's dismissal; the page then drops
        // the query so the field and the panel agree, while the field keeps the focus.
        Assert.Contains("private void CloseSearch()", layout, StringComparison.Ordinal);
        Assert.Contains("_searchOpen = false;", layout, StringComparison.Ordinal);
        Assert.Contains("_query = null;", layout, StringComparison.Ordinal);
    }

    private static string Read(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(QuickSearchSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
