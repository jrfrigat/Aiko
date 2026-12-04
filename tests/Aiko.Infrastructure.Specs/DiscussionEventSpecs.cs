using Aiko.Application.Contracts;
using Aiko.Infrastructure.Discussion;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// A note written into a card's discussion is announced on the project's event stream, so an open card
/// can re-read its feed; a store built without a publisher still writes the note.
/// </summary>
public sealed class DiscussionEventSpecs
{
    [Fact]
    public async Task Appending_a_note_announces_it()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var card = InfrastructureSpecs.CreateCard(
                context.Project.Id,
                "TASK-DISCUSSION-EVENT",
                1);
            await context.Cards.SaveAsync(card, 0, CancellationToken.None);
            var discussion = new FileCardDiscussionStore(
                context.Catalog,
                context.Cards,
                context.Events);

            await discussion.AppendAsync(
                card.Reference,
                "cline",
                "a note from an agent",
                origin: null,
                CancellationToken.None);

            var journal = await context.EventJournal.ReadAsync(
                context.Project.Id,
                0,
                200,
                CancellationToken.None);
            var announced = Assert.Single(
                journal,
                aikoEvent => aikoEvent.Type == AikoEventTypes.DiscussionUpdated);
            Assert.Equal(context.Project.Id, announced.ProjectId);
            Assert.Contains(card.Reference.CardId, announced.PayloadJson, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_store_without_a_publisher_still_writes_the_note()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var card = InfrastructureSpecs.CreateCard(
                context.Project.Id,
                "TASK-DISCUSSION-LOCAL",
                1);
            await context.Cards.SaveAsync(card, 0, CancellationToken.None);
            var discussion = new FileCardDiscussionStore(context.Catalog, context.Cards);

            await discussion.AppendAsync(
                card.Reference,
                "cline",
                "a note without a stream",
                origin: null,
                CancellationToken.None);

            var notes = await discussion.ListAsync(card.Reference, CancellationToken.None);
            var note = Assert.Single(notes);
            Assert.Equal("a note without a stream", note.Body);
        });
    }
}
