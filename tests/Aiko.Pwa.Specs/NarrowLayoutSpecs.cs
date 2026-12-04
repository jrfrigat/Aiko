using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// The main screens fit a phone: chart panels never ask for more width than the page has, the dashboard
/// table scrolls inside its own frame (and can take focus), panel headers wrap their opposite tag or
/// action, and the board's own actions keep their full labels (TASK-448).
/// </summary>
public sealed class NarrowLayoutSpecs
{
    [Fact]
    public void The_chart_panels_never_ask_for_more_than_the_page()
    {
        var css = Read("src", "Aiko.Pwa", "wwwroot", "css", "app.css");

        // A 22rem minimum is wider than a 320px screen: the column has to fall back to the container's
        // own width instead of stretching the grid past it.
        Assert.Contains("minmax(min(22rem, 100%), 1fr)", css, StringComparison.Ordinal);
    }

    [Fact]
    public void The_dashboard_table_scrolls_inside_its_own_frame_and_takes_focus()
    {
        var css = Read("src", "Aiko.Pwa", "wwwroot", "css", "app.css");
        var page = Read("src", "Aiko.Pwa", "Pages", "Dashboard.razor");

        Assert.Contains("overflow-x: auto", Rule(css, ".aiko-table"), StringComparison.Ordinal);
        // A scroll container nobody can focus is a scroll container a keyboard cannot use.
        Assert.Contains(
            "<div class=\"aiko-table\" tabindex=\"0\" role=\"region\" aria-label=\"@Loc.Get(\"ProjectsRegistered\")\">",
            page,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Panel_headers_wrap_their_opposite_tag_or_action()
    {
        var css = Read("src", "Aiko.Pwa", "wwwroot", "css", "app.css");
        const string selector = ".aiko-panel .flare-stack--row.flare-stack--justify-space-between";

        var start = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.True(start >= 0, "panel headers need a narrow-screen wrap rule");

        // The rule lives inside the phone breakpoint, not at every width.
        var media = css.LastIndexOf("@media", start, StringComparison.Ordinal);
        Assert.True(media >= 0);
        Assert.Contains("max-width: 30rem", css[media..start], StringComparison.Ordinal);
        Assert.Contains("flex-wrap: wrap", Rule(css, selector), StringComparison.Ordinal);
    }

    [Fact]
    public void The_stats_actions_and_the_board_actions_wrap()
    {
        var stats = Read("src", "Aiko.Pwa", "Pages", "StatsPage.razor");
        var board = Read("src", "Aiko.Pwa", "Pages", "BoardView.razor");

        Assert.Contains("Wrap=\"true\"", AfterHint(stats), StringComparison.Ordinal);
        Assert.Contains(
            "<FlareStack Row=\"true\" Gap=\"FlareSpacing.XSmall\" Wrap=\"true\" Class=\"aiko-actions\">",
            board,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_registered_projects_header_wraps_its_button()
    {
        var page = Read("src", "Aiko.Pwa", "Pages", "Dashboard.razor");

        // The heading and the "add project" button share one row; the button keeps its label on its own
        // line rather than being squeezed by the heading on a phone.
        Assert.Contains(
            "<FlareStack Row=\"true\" Align=\"FlareAlignItems.Center\" Justify=\"FlareJustifyContent.SpaceBetween\" Gap=\"FlareSpacing.XSmall\" Wrap=\"true\">",
            page,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_settings_columns_stack_on_a_narrow_screen()
    {
        var css = Read("src", "Aiko.Pwa", "wwwroot", "css", "app.css");

        // The paired selector only exists in the stacking rule; the base rule names each column alone.
        var narrow = css.IndexOf(".aiko-settings__narrow,", StringComparison.Ordinal);
        Assert.True(narrow >= 0, "the settings columns should stack as a pair");

        var media = css.LastIndexOf("@media", narrow, StringComparison.Ordinal);
        Assert.True(media >= 0);
        Assert.Contains("max-width: 47.9375rem", css[media..narrow], StringComparison.Ordinal);

        var wide = css.IndexOf(".aiko-settings__wide {", narrow, StringComparison.Ordinal);
        Assert.True(wide > narrow, "the stacking rule should name both columns");
        var rule = css[wide..css.IndexOf('}', wide)];
        Assert.Contains("grid-column: 1 / -1", rule, StringComparison.Ordinal);
    }

    /// <summary>The header's action stack, read from the hint that precedes it.</summary>
    private static string AfterHint(string stats)
    {
        var hint = stats.IndexOf("@Loc.Get(\"ProjectOverviewHint\")", StringComparison.Ordinal);
        Assert.True(hint >= 0, "the stats header should keep its overview hint");
        var lineEnd = stats.IndexOf('\n', hint);
        return stats[lineEnd..Math.Min(stats.Length, lineEnd + 400)];
    }

    private static string Rule(string css, string selector)
    {
        var start = css.IndexOf($"{selector} {{", StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing rule: {selector}");
        var end = css.IndexOf('}', start);
        Assert.True(end > start, $"unterminated rule: {selector}");
        return css[start..end];
    }

    private static string Read(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(NarrowLayoutSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
