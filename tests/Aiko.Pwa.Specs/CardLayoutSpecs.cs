using System.Text.RegularExpressions;
using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// A card page fits a phone: the banner's counters wrap instead of being clipped by its own plane, and
/// the card's actions stack full width once the connected row can no longer hold them (TASK-447).
/// </summary>
public sealed class CardLayoutSpecs
{
    [Fact]
    public void The_banners_counters_wrap_inside_their_plane()
    {
        var page = Read("src", "Aiko.Pwa", "Pages", "CardPage.razor");

        // The banner is a FlarePaper with overflow hidden; a counters row that cannot wrap is wider than
        // the phone and its last figures are simply cut off.
        Assert.Contains("Wrap=\"true\" Class=\"aiko-banner__counters\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_card_actions_stack_on_a_narrow_screen()
    {
        var page = Read("src", "Aiko.Pwa", "Pages", "CardPage.razor");
        var css = Read("src", "Aiko.Pwa", "wwwroot", "css", "app.css");

        Assert.Contains("Class=\"aiko-card-actions\"", page, StringComparison.Ordinal);

        // A connected group is one row and its overflow scrolls sideways; three actions with their full
        // labels do not fit a 320px page, so below 30rem the group becomes a column and each button takes
        // the full width. The actions stay visible, tappable and in the tab order.
        var block = Regex.Match(
            css,
            @"@media\s*\(max-width:\s*30rem\)\s*\{(?<body>.*?)\n\}",
            RegexOptions.Singleline);
        Assert.True(block.Success, "the card actions need a narrow-screen rule");
        Assert.Contains(".aiko-card-actions .flare-btn-group", block.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("flex-direction: column", block.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains(".aiko-card-actions .flare-btn-group > .flare-btn", block.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("width: 100%", block.Groups["body"].Value, StringComparison.Ordinal);
    }

    private static string Read(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(CardLayoutSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
