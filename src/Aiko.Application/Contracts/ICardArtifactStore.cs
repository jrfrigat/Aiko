using Aiko.Domain.Cards;

namespace Aiko.Application.Contracts;

/// <summary>
/// Store of card artifacts; paths are confined to the card directory and Aiko's own card files are not
/// artifacts.
/// </summary>
public interface ICardArtifactStore
{
    /// <summary>
    /// Lists all artifact files of the card with relative paths.
    /// </summary>
    ValueTask<IReadOnlyList<CardArtifactSummary>> ListAsync(
        CardReference card,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads a text artifact by relative path or returns null.
    /// </summary>
    ValueTask<CardArtifactDocument?> ReadAsync(
        CardReference card,
        string path,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads an artifact as bytes by relative path or returns null.
    /// </summary>
    ValueTask<CardArtifactDownload?> ReadBytesAsync(
        CardReference card,
        string path,
        CancellationToken cancellationToken);

    /// <summary>
    /// Saves a text artifact with an optimistic version check against the current
    /// <see cref="CardArtifactDocument.Version"/>.
    /// </summary>
    ValueTask<CardArtifactDocument> SaveAsync(
        CardReference card,
        string path,
        string content,
        string? expectedVersion,
        CancellationToken cancellationToken);

    /// <summary>
    /// Imports a file's bytes under <paramref name="path"/>, replacing an existing file only when
    /// <paramref name="expectedVersion"/> matches its current version.
    /// </summary>
    /// <exception cref="ArtifactConflictException">The expected version does not match.</exception>
    ValueTask<CardArtifactSummary> ImportAsync(
        CardReference card,
        string path,
        ReadOnlyMemory<byte> content,
        string? expectedVersion,
        CancellationToken cancellationToken);
}

/// <summary>
/// A card artifact read as bytes, for a file the editor does not decode as text.
/// </summary>
public sealed record CardArtifactDownload(
    string Path,
    byte[] Content,
    string Version,
    DateTimeOffset LastModifiedAt);
