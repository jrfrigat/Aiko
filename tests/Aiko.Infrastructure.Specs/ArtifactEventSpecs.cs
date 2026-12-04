using Aiko.Application.Contracts;
using Aiko.Infrastructure.Cards;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// An artifact written into a card's directory is announced on the project's event stream, so an open
/// card re-reads its documents; a store built without a publisher still writes the file.
/// </summary>
public sealed class ArtifactEventSpecs
{
    [Fact]
    public async Task Saving_and_importing_an_artifact_announce_it()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var card = InfrastructureSpecs.CreateCard(
                context.Project.Id,
                "TASK-ARTIFACT-EVENT",
                1);
            await context.Cards.SaveAsync(card, 0, CancellationToken.None);
            var artifacts = new FileCardArtifactStore(
                context.Catalog,
                context.Cards,
                context.Events);

            await artifacts.SaveAsync(
                card.Reference,
                "notes/design.md",
                "the design",
                expectedVersion: null,
                CancellationToken.None);
            await artifacts.ImportAsync(
                card.Reference,
                "image.bin",
                new byte[] { 1, 2, 3 },
                expectedVersion: null,
                CancellationToken.None);

            var journal = await context.EventJournal.ReadAsync(
                context.Project.Id,
                0,
                200,
                CancellationToken.None);
            var announced = journal
                .Where(aikoEvent => aikoEvent.Type == AikoEventTypes.ArtifactsUpdated)
                .ToArray();
            Assert.Equal(2, announced.Length);
            Assert.All(announced, aikoEvent => Assert.Equal(context.Project.Id, aikoEvent.ProjectId));
            Assert.Contains("notes/design.md", announced[0].PayloadJson, StringComparison.Ordinal);
            Assert.Contains(card.Reference.CardId, announced[0].PayloadJson, StringComparison.Ordinal);
            Assert.Contains("image.bin", announced[1].PayloadJson, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_store_without_a_publisher_still_writes_the_artifact()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var card = InfrastructureSpecs.CreateCard(
                context.Project.Id,
                "TASK-ARTIFACT-LOCAL",
                1);
            await context.Cards.SaveAsync(card, 0, CancellationToken.None);
            var artifacts = new FileCardArtifactStore(context.Catalog, context.Cards);

            var saved = await artifacts.SaveAsync(
                card.Reference,
                "local.md",
                "written locally",
                expectedVersion: null,
                CancellationToken.None);

            Assert.Equal("local.md", saved.Path);
            var listed = await artifacts.ListAsync(card.Reference, CancellationToken.None);
            Assert.Contains(listed, artifact => artifact.Path == "local.md");
        });
    }
}
