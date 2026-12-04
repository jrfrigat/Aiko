namespace Aiko.Application.Contracts;

/// <summary>
/// A single change notification of a project: an append-only record persisted in SQLite and broadcast live to
/// subscribers (SSE). The payload is a JSON document whose shape depends on the event type.
/// </summary>
public sealed record AikoEvent(
    long Id,
    string ProjectId,
    string Type,
    DateTimeOffset OccurredAtUtc,
    string PayloadJson);

/// <summary>
/// Well-known Aiko event types.
/// </summary>
public static class AikoEventTypes
{
    /// <summary>A card was created or changed; the payload is the card JSON.</summary>
    public const string CardUpdated = "card.updated";

    /// <summary>The relation set of the project changed; there is no payload.</summary>
    public const string RelationsUpdated = "relations.updated";

    /// <summary>
    /// A note was appended to a card's discussion. The payload is the
    /// <see cref="CardDiscussionChanged"/> JSON.
    /// </summary>
    public const string DiscussionUpdated = "discussion.updated";

    /// <summary>
    /// An artifact of a card was saved or imported. The payload is the
    /// <see cref="CardArtifactsChanged"/> JSON.
    /// </summary>
    public const string ArtifactsUpdated = "artifacts.updated";

    /// <summary>A stage execution changed; the payload is the StageExecution JSON.</summary>
    public const string ExecutionUpdated = "execution.updated";

    /// <summary>
    /// A line of agent output was recorded for a stage execution. The payload is the
    /// <see cref="ExecutionLogLine"/> JSON; a client that missed lines reads them from the log endpoint.
    /// </summary>
    public const string ExecutionLog = "execution.log";

    /// <summary>The project's command queue changed: a command was placed, taken or closed. The payload is the
    /// <see cref="Aiko.Domain.Execution.CardCommand"/> JSON.</summary>
    public const string CommandsUpdated = "commands.updated";

    /// <summary>The project's release history changed: a release was recorded. The payload is the
    /// <see cref="ReleaseRecord"/> JSON.</summary>
    public const string ReleasesUpdated = "releases.updated";

    /// <summary>
    /// The project's release plans changed: a plan was created, its composition changed, or a version was
    /// released and its plan closed. The payload is the whole <see cref="ReleasePlanDocument"/> - closing a
    /// plan changes two plans at once - so the subscriber sees the picture after the change.
    /// </summary>
    public const string ReleasePlanUpdated = "release-plan.updated";

    /// <summary>A card was created here on behalf of another project. The payload names the created card and
    /// the target project; the target's own journal carries the matching <see cref="CardUpdated"/>.</summary>
    public const string CrossProjectCardCreated = "cross-project.card-created";
}
