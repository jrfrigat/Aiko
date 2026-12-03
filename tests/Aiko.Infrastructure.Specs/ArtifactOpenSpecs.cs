using Aiko.Infrastructure.Cards;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// Opening an artifact hands a file to another program, so it resolves the path exactly as the store
/// does: a path that climbs out of the card's folder, is absolute, or names one of Aiko's own card files
/// never becomes a file an open could reach. Any file type may be opened.
/// </summary>
public sealed class ArtifactOpenSpecs
{
    [Fact]
    public void An_artifact_path_that_leaves_the_card_folder_is_refused()
    {
        var card = Path.Combine(Path.GetTempPath(), $"aiko-card-{Guid.NewGuid():N}");
        Directory.CreateDirectory(card);
        try
        {
            Assert.Equal(
                Path.GetFullPath(Path.Combine(card, "notes", "analysis.md")),
                CardArtifactPaths.ResolveArtifactPath(card, "notes/analysis.md"));
            Assert.Equal(
                Path.GetFullPath(Path.Combine(card, "analysis.md")),
                CardArtifactPaths.ResolveArtifactPath(card, "analysis.md"));
            Assert.Equal(
                Path.GetFullPath(Path.Combine(card, "assets", "logo.png")),
                CardArtifactPaths.ResolveArtifactPath(card, "assets/logo.png"));

            // A climb, an absolute path and Aiko's own card files are all refused before anything is opened.
            Assert.Throws<ArgumentException>(() => CardArtifactPaths.ResolveArtifactPath(card, "../escape.md"));
            Assert.Throws<ArgumentException>(() => CardArtifactPaths.ResolveArtifactPath(card, "..\\escape.md"));
            Assert.Throws<ArgumentException>(() => CardArtifactPaths.ResolveArtifactPath(card, Path.GetTempPath()));
            Assert.Throws<ArgumentException>(() => CardArtifactPaths.ResolveArtifactPath(card, "card.json"));
            Assert.Throws<ArgumentException>(() => CardArtifactPaths.ResolveArtifactPath(card, "discussion.json"));
            Assert.Throws<ArgumentException>(() =>
                CardArtifactPaths.ResolveArtifactPath(card, "memory-candidates/mc_test.json"));
        }
        finally
        {
            Directory.Delete(card, recursive: true);
        }
    }

    [Fact]
    public void A_relative_path_is_normalised_before_it_is_used()
    {
        Assert.Equal("a/b.md", CardArtifactPaths.NormalizeRelativePath("a\\b.md"));
        Assert.Equal("a/b.png", CardArtifactPaths.NormalizeRelativePath("a\\b.png"));
        // An absolute path is refused however it is written, and so is any step that is not a file name.
        Assert.Throws<ArgumentException>(() => CardArtifactPaths.NormalizeRelativePath("/a/b.md"));
        Assert.Throws<ArgumentException>(() => CardArtifactPaths.NormalizeRelativePath("a/./b.md"));
        Assert.Throws<ArgumentException>(() => CardArtifactPaths.NormalizeRelativePath("a/../b.md"));
    }
}
