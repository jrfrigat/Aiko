using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Server.Contracts;

namespace Aiko.Server.Endpoints;

/// <summary>
/// Card artifact endpoints: listing, reading, saving, importing and downloading artifacts.
/// </summary>
internal static class ArtifactEndpoints
{
    /// <summary>
    /// Maximum size of an imported artifact, matching the store.
    /// </summary>
    private const long MaxImportBytes = 25 * 1024 * 1024;

    /// <summary>
    /// Maps the artifact listing, reading, saving, importing and downloading routes.
    /// </summary>
    public static void MapArtifactEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/v1/projects/{projectId}/cards/{cardId}/artifacts",
            async (
                string projectId,
                string cardId,
                ICardArtifactStore artifacts,
                CancellationToken cancellationToken) =>
            {
                return Results.Ok(await artifacts.ListAsync(
                    new CardReference(projectId, cardId),
                    cancellationToken));
            });
        app.MapGet(
            "/api/v1/projects/{projectId}/cards/{cardId}/artifact",
            async (
                string projectId,
                string cardId,
                string path,
                ICardArtifactStore artifacts,
                CancellationToken cancellationToken) =>
            {
                var document = await artifacts.ReadAsync(
                    new CardReference(projectId, cardId),
                    path,
                    cancellationToken);
                return document is null ? Results.NotFound() : Results.Ok(document);
            });
        app.MapPut(
            "/api/v1/projects/{projectId}/cards/{cardId}/artifact",
            async (
                string projectId,
                string cardId,
                UpdateArtifactRequest request,
                ICardArtifactStore artifacts,
                CancellationToken cancellationToken) =>
            {
                return Results.Ok(await artifacts.SaveAsync(
                    new CardReference(projectId, cardId),
                    request.Path,
                    request.Content,
                    request.ExpectedVersion,
                    cancellationToken));
            });
        app.MapGet(
            "/api/v1/projects/{projectId}/cards/{cardId}/artifact/download",
            async (
                string projectId,
                string cardId,
                string path,
                ICardArtifactStore artifacts,
                CancellationToken cancellationToken) =>
            {
                var file = await artifacts.ReadBytesAsync(
                    new CardReference(projectId, cardId),
                    path,
                    cancellationToken);
                return file is null
                    ? Results.NotFound()
                    : Results.File(
                        file.Content,
                        "application/octet-stream",
                        Path.GetFileName(file.Path));
            });
        app.MapPost(
            "/api/v1/projects/{projectId}/cards/{cardId}/artifact/import",
            async (
                string projectId,
                string cardId,
                string path,
                string? expectedVersion,
                HttpRequest request,
                ICardArtifactStore artifacts,
                CancellationToken cancellationToken) =>
            {
                if (request.ContentLength is > MaxImportBytes)
                {
                    throw new ArgumentException(
                        $"Imported file exceeds the {MaxImportBytes} byte limit.",
                        nameof(request));
                }

                using var buffer = new MemoryStream();
                await request.Body.CopyToAsync(buffer, cancellationToken);
                if (buffer.Length > MaxImportBytes)
                {
                    throw new ArgumentException(
                        $"Imported file exceeds the {MaxImportBytes} byte limit.",
                        nameof(request));
                }

                return Results.Ok(await artifacts.ImportAsync(
                    new CardReference(projectId, cardId),
                    path,
                    buffer.ToArray(),
                    string.IsNullOrWhiteSpace(expectedVersion) ? null : expectedVersion,
                    cancellationToken));
            });
        app.MapPost(
            "/api/v1/projects/{projectId}/cards/{cardId}/artifact/open",
            async (
                string projectId,
                string cardId,
                OpenArtifactRequest request,
                IArtifactOpener opener,
                CancellationToken cancellationToken) =>
            {
                await opener.OpenAsync(
                    new CardReference(projectId, cardId),
                    request.Path,
                    request.Target,
                    cancellationToken);
                return Results.NoContent();
            });
    }
}
