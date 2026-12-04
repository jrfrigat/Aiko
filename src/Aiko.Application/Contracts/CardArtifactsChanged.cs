namespace Aiko.Application.Contracts;

/// <summary>
/// An artifact of a card was written. The payload names the card and the artifact so an open screen can
/// re-read the list and the document that changed; the file itself is read from the card, not from the
/// event.
/// </summary>
/// <param name="CardId">Card the artifact belongs to.</param>
/// <param name="Path">Normalized path of the artifact inside the card's directory.</param>
public sealed record CardArtifactsChanged(string CardId, string Path);
