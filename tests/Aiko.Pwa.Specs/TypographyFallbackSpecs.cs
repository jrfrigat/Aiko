using Aiko.Theme.StitchFlow;
using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// The interface keeps its roles and readability when Google Fonts cannot be fetched: both faces name the
/// system families they fall back to, so the browser's default serif is never the only answer (TASK-446).
/// </summary>
public sealed class TypographyFallbackSpecs
{
    [Fact]
    public void The_ui_font_falls_back_to_a_readable_sans_serif()
    {
        var font = StitchFlowTheme.UiFont;

        // Inter stays first, so a reachable network changes nothing.
        Assert.StartsWith("'Inter'", font, StringComparison.Ordinal);
        // And the rest is a sans-serif stack that covers Cyrillic on each platform.
        Assert.Contains("ui-sans-serif", font, StringComparison.Ordinal);
        Assert.Contains("system-ui", font, StringComparison.Ordinal);
        Assert.Contains("'Segoe UI'", font, StringComparison.Ordinal);
        Assert.EndsWith("sans-serif", font, StringComparison.Ordinal);
    }

    [Fact]
    public void The_mono_font_keeps_its_system_fallbacks()
    {
        var font = StitchFlowTheme.MonoFontStack;

        Assert.StartsWith("'JetBrains Mono'", font, StringComparison.Ordinal);
        Assert.Contains("ui-monospace", font, StringComparison.Ordinal);
        Assert.EndsWith("monospace", font, StringComparison.Ordinal);
    }
}
