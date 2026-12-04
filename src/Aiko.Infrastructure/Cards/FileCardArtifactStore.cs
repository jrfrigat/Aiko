using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Infrastructure.Projects;
using Aiko.Infrastructure.Threading;

namespace Aiko.Infrastructure.Cards;

/// <summary>
/// File-based store of card artifacts: paths strictly inside the card
/// directory, symlink-traversal protection and SHA-256 versioning for conflicts.
/// </summary>
public sealed class FileCardArtifactStore(
    IProjectCatalog projects,
    ICardStore cards,
    IAikoEventPublisher? events = null) : ICardArtifactStore
{
    /// <summary>
    /// Maximum artifact content length in characters.
    /// </summary>
    private const int MaxContentLength = 2_000_000;

    /// <summary>
    /// Maximum imported file size in bytes.
    /// </summary>
    private const long MaxImportLength = 25 * 1024 * 1024;

    /// <summary>
    /// Reference-counted per-artifact locks; idle keys are dropped automatically.
    /// </summary>
    private readonly KeyedLockStore locks = new();

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<CardArtifactSummary>> ListAsync(
        CardReference card,
        CancellationToken cancellationToken)
    {
        var cardDirectory = await CardArtifactPaths.FindCardDirectoryAsync(projects, cards, card, cancellationToken);
        if (!Directory.Exists(cardDirectory))
        {
            return [];
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        return Directory.EnumerateFiles(cardDirectory, "*", options)
            .Select(path =>
            {
                var relative = Path.GetRelativePath(cardDirectory, path).Replace('\\', '/');
                var info = new FileInfo(path);
                return new CardArtifactSummary(relative, info.Length, info.LastWriteTimeUtc);
            })
            .Where(artifact => !CardArtifactPaths.IsInternalArtifact(artifact.Path))
            .OrderBy(document => document.Path, StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public async ValueTask<CardArtifactDocument?> ReadAsync(
        CardReference card,
        string path,
        CancellationToken cancellationToken)
    {
        var cardDirectory = await CardArtifactPaths.FindCardDirectoryAsync(projects, cards, card, cancellationToken);
        var artifactPath = CardArtifactPaths.ResolveArtifactPath(cardDirectory, path);
        CardArtifactPaths.EnsureNoReparsePoints(cardDirectory, artifactPath);
        if (!File.Exists(artifactPath))
        {
            return null;
        }

        var content = await File.ReadAllTextAsync(artifactPath, cancellationToken);
        var info = new FileInfo(artifactPath);
        return new CardArtifactDocument(
            CardArtifactPaths.NormalizeRelativePath(path),
            content,
            ComputeVersion(content),
            info.LastWriteTimeUtc);
    }

    /// <inheritdoc />
    public async ValueTask<CardArtifactDownload?> ReadBytesAsync(
        CardReference card,
        string path,
        CancellationToken cancellationToken)
    {
        var cardDirectory = await CardArtifactPaths.FindCardDirectoryAsync(projects, cards, card, cancellationToken);
        var artifactPath = CardArtifactPaths.ResolveArtifactPath(cardDirectory, path);
        CardArtifactPaths.EnsureNoReparsePoints(cardDirectory, artifactPath);
        if (!File.Exists(artifactPath))
        {
            return null;
        }

        var content = await File.ReadAllBytesAsync(artifactPath, cancellationToken);
        var info = new FileInfo(artifactPath);
        return new CardArtifactDownload(
            CardArtifactPaths.NormalizeRelativePath(path),
            content,
            ComputeVersion(content),
            info.LastWriteTimeUtc);
    }

    /// <inheritdoc />
    public async ValueTask<CardArtifactDocument> SaveAsync(
        CardReference card,
        string path,
        string content,
        string? expectedVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > MaxContentLength)
        {
            throw new ArgumentException(
                $"Artifact exceeds the {MaxContentLength} character limit.",
                nameof(content));
        }

        var cardDirectory = await CardArtifactPaths.FindCardDirectoryAsync(projects, cards, card, cancellationToken);
        var artifactPath = CardArtifactPaths.ResolveArtifactPath(cardDirectory, path);
        var lockKey = $"{card.ProjectId}/{card.CardId}/{CardArtifactPaths.NormalizeRelativePath(path)}";

        using (await locks.LockAsync(lockKey, cancellationToken))
        {
            CardArtifactPaths.EnsureNoReparsePoints(cardDirectory, artifactPath);
            var existingContent = File.Exists(artifactPath)
                ? await File.ReadAllTextAsync(artifactPath, cancellationToken)
                : null;
            var actualVersion = existingContent is null ? null : ComputeVersion(existingContent);
            if (!StringComparer.Ordinal.Equals(expectedVersion, actualVersion))
            {
                throw new ArtifactConflictException(path, expectedVersion, actualVersion);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(artifactPath)!);
            CardArtifactPaths.EnsureNoReparsePoints(cardDirectory, artifactPath);
            await WriteAtomicallyAsync(artifactPath, content, cancellationToken);
            var info = new FileInfo(artifactPath);
            var normalized = CardArtifactPaths.NormalizeRelativePath(path);
            // The file is stored; the event follows without the caller's token, so a cancelled request
            // cannot leave an open card showing a list the artifact already left.
            await PublishChangedAsync(card, normalized, CancellationToken.None);
            return new CardArtifactDocument(
                normalized,
                content,
                ComputeVersion(content),
                info.LastWriteTimeUtc);
        }
    }

    /// <inheritdoc />
    public async ValueTask<CardArtifactSummary> ImportAsync(
        CardReference card,
        string path,
        ReadOnlyMemory<byte> content,
        string? expectedVersion,
        CancellationToken cancellationToken)
    {
        if (content.Length > MaxImportLength)
        {
            throw new ArgumentException(
                $"Imported file exceeds the {MaxImportLength} byte limit.",
                nameof(content));
        }

        var cardDirectory = await CardArtifactPaths.FindCardDirectoryAsync(projects, cards, card, cancellationToken);
        var artifactPath = CardArtifactPaths.ResolveArtifactPath(cardDirectory, path);
        var lockKey = $"{card.ProjectId}/{card.CardId}/{CardArtifactPaths.NormalizeRelativePath(path)}";

        using (await locks.LockAsync(lockKey, cancellationToken))
        {
            CardArtifactPaths.EnsureNoReparsePoints(cardDirectory, artifactPath);
            var existingContent = File.Exists(artifactPath)
                ? await File.ReadAllBytesAsync(artifactPath, cancellationToken)
                : null;
            var actualVersion = existingContent is null ? null : ComputeVersion(existingContent);
            if (!StringComparer.Ordinal.Equals(expectedVersion, actualVersion))
            {
                throw new ArtifactConflictException(path, expectedVersion, actualVersion);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(artifactPath)!);
            CardArtifactPaths.EnsureNoReparsePoints(cardDirectory, artifactPath);
            await WriteBytesAtomicallyAsync(artifactPath, content, cancellationToken);
            var info = new FileInfo(artifactPath);
            var normalized = CardArtifactPaths.NormalizeRelativePath(path);
            await PublishChangedAsync(card, normalized, CancellationToken.None);
            return new CardArtifactSummary(
                normalized,
                info.Length,
                info.LastWriteTimeUtc);
        }
    }

    private async ValueTask PublishChangedAsync(
        CardReference card,
        string path,
        CancellationToken cancellationToken)
    {
        if (events is null)
        {
            return;
        }

        var project = await projects.FindAsync(card.ProjectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {card.ProjectId}");
        await events.PublishAsync(
            project.Id,
            AikoEventTypes.ArtifactsUpdated,
            JsonSerializer.Serialize(
                new CardArtifactsChanged(card.CardId, path),
                ProjectJsonContext.Default.CardArtifactsChanged),
            cancellationToken);
    }

    private static async ValueTask WriteAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(
                temporaryPath,
                content,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static async ValueTask WriteBytesAtomicallyAsync(
        string path,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, content.ToArray(), cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string ComputeVersion(string content) =>
        ComputeVersion(Encoding.UTF8.GetBytes(content));

    private static string ComputeVersion(ReadOnlySpan<byte> content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
}
