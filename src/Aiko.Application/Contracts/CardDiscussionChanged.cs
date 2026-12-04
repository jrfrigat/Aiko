namespace Aiko.Application.Contracts;

/// <summary>
/// A note was appended to a card's discussion. The card is named rather than the note: a live screen
/// re-reads the discussion from its own store, so the event only has to say which card changed and the
/// list keeps the order and contents the file has.
/// </summary>
/// <param name="CardId">Card whose discussion changed.</param>
public sealed record CardDiscussionChanged(string CardId);
