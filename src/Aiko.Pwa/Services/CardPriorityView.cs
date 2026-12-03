using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Domain.Prioritization;

namespace Aiko.Pwa.Services;

/// <summary>
/// Reads a card's effective priority from the daemon's own projection, so the backlog, the board and the
/// card page show one number and rank by it the same way.
/// </summary>
/// <remarks>
/// The projection blends the criterion scores with the parents and the size coefficient; a card the snapshot
/// does not carry falls back to its own manual value, which is what a project without criteria ranks by. The
/// fallback lives here rather than on each screen so the three views cannot drift apart.
/// </remarks>
internal static class CardPriorityView
{
    /// <summary>The effective priority of every card in the snapshot, keyed by card id.</summary>
    public static IReadOnlyDictionary<string, decimal> EffectiveByCard(ProjectBoardSnapshot? board) =>
        board is null
            ? new Dictionary<string, decimal>(StringComparer.Ordinal)
            : board.CardPriorities
                .GroupBy(priority => priority.CardId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Snapshot.EffectivePriority,
                    StringComparer.Ordinal);

    /// <summary>The card's effective priority, or its own value when the snapshot does not carry it.</summary>
    public static decimal Effective(Card card, IReadOnlyDictionary<string, decimal> byCard) =>
        byCard.TryGetValue(card.Reference.CardId, out var priority)
            ? priority
            : PriorityCalculator.ManualScore(card.OwnPriority);
}
