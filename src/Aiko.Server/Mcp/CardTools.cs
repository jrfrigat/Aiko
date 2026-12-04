using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using Aiko.Application.Agents;
using Aiko.Application.Cards;
using Aiko.Application.Contracts;
using Aiko.Application.Releases;
using Aiko.Domain.Cards;
using Aiko.Domain.Execution;
using Aiko.Domain.Prioritization;
using Aiko.Domain.Workflow;
using Aiko.Server.Contracts;
using Aiko.Server.Workflow;

namespace Aiko.Server.Mcp;

/// <summary>
/// MCP tools for cards and their relations: listing, reading, creating,
/// updating, taking, linking and starting work in a linked project.
/// </summary>
[McpServerToolType]
internal sealed class CardTools(
    IHttpContextAccessor httpContextAccessor,
    IProjectCatalog projects,
    ICardStore cards,
    IRelationStore relations,
    IProjectDefinitionStore definitions,
    IProjectLinkStore links,
    ICardDiscussionStore discussion,
    ICardBlockers blockers,
    ICardArtifactStore artifacts,
    IExecutionCoordinator executions,
    IExecutionLaunchService launches,
    IAgentConfigService agents,
    IAppSettingsService settings,
    IIdempotencyStore idempotency,
    ReleasePlanInflow releasePlanInflow) : ProjectToolBase(httpContextAccessor, projects, idempotency)
{
    [McpServerTool(Name = "aiko_list_cards", Title = "List Aiko cards")]
    [Description(
        "Lists cards in the current project. By default only active cards are returned - the archive stays "
        + "out, which is what the board shows. The list is thin: enough to find a card and decide about it; "
        + "read one card whole with aiko_get_card. fullCards is for a small, filtered set of whole documents; "
        + "includeArchived adds the archive and is for looking back, not for finding current work.")]
    public async Task<string> ListCardsAsync(
        [Description("Optional card kind: story, task, or any type the project defines. Pass null for all.")]
        string? kind = null,
        [Description("Optional stage id. Pass null for all stages.")]
        string? stageId = null,
        [Description(
            "True to include the archived cards as well as the active ones. The default, false, lists only "
            + "active cards - the board a person sees. Use it rarely: it is for history and audits, not for "
            + "finding current work.")]
        bool includeArchived = false,
        [Description(
            "Optional text matched against a card's id or title, ignoring case. Use it to find one card without "
            + "listing the project.")]
        string? search = null,
        [Description(
            "True to answer with the whole cards. Rarely needed: it returns every card's requirements and "
            + "metadata and can be very large, so it is allowed only together with kind, stageId or search. "
            + "For one card, read it with aiko_get_card.")]
        bool fullCards = false,
        CancellationToken cancellationToken = default)
    {
        var projectId = GetProjectId();
        var query = search?.Trim();
        if (fullCards &&
            string.IsNullOrWhiteSpace(kind) &&
            string.IsNullOrWhiteSpace(stageId) &&
            string.IsNullOrEmpty(query))
        {
            throw new InvalidOperationException(
                "aiko_list_cards cannot answer with the whole cards of the entire project: pass kind, stageId "
                + "or search to narrow it, or read one card with aiko_get_card. The thin list is the default "
                + "and is enough to find a card.");
        }

        var stored = await cards.ListAsync(projectId, cancellationToken);
        var result = includeArchived ? stored : CardArchiving.OnBoard(stored);
        if (!string.IsNullOrEmpty(query))
        {
            result = result
                .Where(card =>
                    card.Reference.CardId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    card.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        if (!string.IsNullOrWhiteSpace(kind))
        {
            var parsedKind = ParseCardKind(kind);
            result = result.Where(card =>
                StringComparer.OrdinalIgnoreCase.Equals(card.Kind, parsedKind)).ToArray();
        }

        if (!string.IsNullOrWhiteSpace(stageId))
        {
            result = result
                .Where(card => StringComparer.Ordinal.Equals(card.StageId, stageId))
                .ToArray();
        }

        return CardAnswer.List(result, fullCards);
    }

    [McpServerTool(Name = "aiko_get_card", Title = "Get Aiko card")]
    [Description("Gets the full card including declared and actual changed files.")]
    public async Task<string> GetCardAsync(
        [Description("Card id, for example TASK-001.")]
        string cardId,
        [Description(
            "Read the card from this linked project instead of the current one, by its id or handle. Left "
            + "out, the card is read from the current project.")]
        string? projectId = null,
        CancellationToken cancellationToken = default)
    {
        // A reader may name a linked neighbour: the same card store backs every project, so the card is read
        // where it lives rather than opened from the neighbour's .aiko files.
        var (_, target, _) = await ResolveTargetAsync(projectId, cancellationToken);
        var card = await cards.FindAsync(
            new CardReference(target.Id, cardId),
            cancellationToken);
        if (card is null)
        {
            return $"Card '{cardId}' was not found.";
        }

        // The card carries who blocks it, so an agent reading a card before starting a stage sees the order
        // without having to be refused first: the document and the start gate quote the same rule. The blockers
        // are added beside the card's own fields instead of wrapping them, so a caller that reads 'title' or
        // 'stageId' keeps working.
        var blockedBy = await blockers.UnfinishedAsync(card.Reference, cancellationToken);
        var document = JsonSerializer.SerializeToNode(card, ServerJsonContext.Default.Card)
            ?? throw new InvalidOperationException($"Card '{cardId}' could not be serialized.");
        document["blockedBy"] = JsonSerializer.SerializeToNode(
            blockedBy
                .Select(blocker => new CardBlockerView(
                    blocker.CardId,
                    blocker.Title,
                    blocker.StageId,
                    blocker.StageTitle))
                .ToArray(),
            ServerJsonContext.Default.IReadOnlyListCardBlockerView);
        // What sits beside the card is part of reading it: requirements often only point at issue.md, and a
        // stage's artifacts are the work the stages before it left. The paths come along, and the issue
        // document's own text with them - one read that saves the step a caller would otherwise have to know
        // to take. Other artifacts are read on demand: a card's implementation.md is not something every
        // reader of the card wants to pay for.
        var cardArtifacts = await artifacts.ListAsync(card.Reference, cancellationToken);
        document["artifacts"] = JsonSerializer.SerializeToNode(
            cardArtifacts.Select(artifact => artifact.Path).ToArray(),
            ServerJsonContext.Default.StringArray);
        var issue = await artifacts.ReadAsync(card.Reference, "issue.md", cancellationToken);
        document["issue"] = issue?.Content;

        return document.ToJsonString();
    }

    [McpServerTool(Name = "aiko_create_card", Title = "Create Aiko card")]
    [Description(
        "Creates a card of any type the project defines at revision 1 in the current project. The card lands in "
        + "its workflow's backlog, and Aiko names it, so pass no id unless importing one that already has an "
        + "id. Leave size and criteria out when the person did not set them.")]
    public async Task<string> CreateCardAsync(
        [Description("Card kind: story, task, or any type this project defines.")]
        string kind,
        [Description("Human-readable title.")]
        string title,
        [Description("Own priority score, zero or greater.")]
        decimal ownPriority,
        [Description(
            "Stable file-safe card id, only when importing a card that already has one. Leave it out and "
            + "Aiko invents the next free id for the type, for example TASK-3.")]
        [Optional] string? cardId,
        [Description("Workflow id that defines the type, for example story or task. Defaults to the kind's own id.")]
        [Optional] string? workflowId,
        [Description("Declared scope file patterns.")]
        [Optional] string[]? declaredScopeFiles,
        [Description(
            "Size step from the project's size grid (see aiko_get_project_context). Pick the step whose "
            + "description matches the work; a large step is a plan to split rather than something to start. "
            + "Leave it out when the person did not set one.")]
        [Optional] string? size,
        [Description("What the card is asked to do, when the title alone is not enough.")]
        [Optional] string? requirements,
        [Description(
            "What the user asked for, in their own words - verbatim, or as close as you can get without "
            + "tidying it up into a task. It records what was asked and is fixed once the card leaves the "
            + "backlog, while the requirements go on describing the work.")]
        [Optional] string? request,
        [Description(
            "The version whose plan should take the card, or \"none\" to keep it out of every plan. Leave it "
            + "null to let Aiko choose the version being worked on: a card created while a version is planned "
            + "joins that version's plan, because releasing a version means finishing what grew out of it.")]
        [Optional] string? releasePlan,
        [Description(
            "Why the card is kept out of every plan. Required when releasePlan is \"none\": leaving work out of "
            + "a release is a decision somebody has to be able to read.")]
        [Optional] string? releasePlanReason,
        [Description(
            "Answer with the whole card instead of the compact one. Left out, the answer is the card's "
            + "reference, kind, title, workflow, stage and revision - which is what linking it to its parent "
            + "or estimating it next needs. Pass true only when its texts, scope or plan attribution are "
            + "wanted right away; aiko_get_card reads the whole card at any time.")]
        [Optional] bool? fullCard,
        [Description(
            "Idempotency key for this call. Pass the same value when repeating a call whose answer was lost: "
            + "the repeat then returns the first result instead of creating a second card. Leave it out for a "
            + "call that will not be repeated.")]
        [Optional] string? requestId,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ownPriority);
        await using var call = await BeginCallAsync("aiko_create_card", requestId, cancellationToken);
        if (call.Remembered is { } remembered)
        {
            return remembered;
        }
        // The MCP route may carry the readable handle; the card is filed under the project's own id.
        var project = await GetProjectAsync(cancellationToken);
        var canonicalKind = ParseCardKind(kind);
        var (workflow, backlog, reason) = await CardCreation.ResolveAsync(
            definitions,
            project.Id,
            canonicalKind,
            workflowId,
            cancellationToken);
        if (workflow is null || backlog is null)
        {
            throw new ArgumentException(reason!, nameof(kind));
        }

        var resolvedId = string.IsNullOrWhiteSpace(cardId)
            ? await CardIdGenerator.NextAsync(cards, project.Id, canonicalKind, cancellationToken)
            : cardId.Trim();
        if (await cards.FindAsync(new CardReference(project.Id, resolvedId), cancellationToken) is not null)
        {
            // A taken id used to surface as "revision conflict, expected 0", which reads like a race rather than
            // what it is.
            throw new InvalidOperationException(
                $"Card '{resolvedId}' already exists. Leave cardId out to get the next free id, or work that card: "
                + "read it with aiko_get_card.");
        }
        IReadOnlyDictionary<string, string> metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        metadata = Card.WithText(metadata, Card.RequirementsMetadataKey, requirements);
        metadata = Card.WithText(metadata, Card.RequestMetadataKey, request);
        // Where the card goes is decided before it is written, so what the card says about its plan describes
        // what actually happened rather than what was intended. A refusal to leave it out without a reason
        // reaches the agent as an error, which is the point: the decision has to be readable.
        var attribution = await releasePlanInflow.AttributeAsync(
            project.Id,
            resolvedId,
            releasePlan,
            releasePlanReason,
            cancellationToken);
        metadata = ReleasePlanInflow.WithAttribution(metadata, attribution);

        var card = new Card(
            new CardReference(project.Id, resolvedId),
            canonicalKind,
            title,
            workflow.Id,
            backlog.Id,
            1,
            ownPriority,
            declaredScopeFiles ?? [],
            [],
            metadata,
            Size: string.IsNullOrWhiteSpace(size) ? null : size.Trim());
        await cards.SaveAsync(card, 0, cancellationToken);
        var answer = CardAnswer.For(card, fullCard == true);
        await call.RememberAsync(answer, cancellationToken);
        return answer;
    }

    [McpServerTool(Name = "aiko_estimate_card", Title = "Estimate Aiko card")]
    [Description(
        "Records an estimate: the size step and a score for every criterion the project defines. Read the card "
        + "and aiko_get_project_context first. Only the fields passed are written, so re-scoring readiness "
        + "alone is enough to close a stage. A criterion the project does not define, or a score outside its "
        + "range, is refused.")]
    public async Task<string> EstimateCardAsync(
        [Description("Card id to estimate.")]
        string cardId,
        [Description("Revision read by the caller. The saved revision becomes expectedRevision + 1.")]
        long expectedRevision,
        [Description("Size step from the project's size grid that matches the work.")]
        [Optional] string? size,
        [Description(
            "Scores to write, one \"criterionId=score\" per entry, for example \"complexity=5\". Criteria left "
            + "out keep their stored value, so re-scoring readiness alone is enough to close a stage.")]
        [Optional] string[]? criterionValues,
        [Description("Own priority the estimate implies, as a number, when the criteria are not the whole story.")]
        [Optional] string? ownPriority,
        [Description(
            "True to replace the card's scores with exactly the ones passed, dropping the rest; left out, the "
            + "passed scores are merged into the stored ones.")]
        [Optional] bool? replaceScores,
        [Description(
            "Idempotency key for this call. Pass the same value when repeating a call whose answer was lost: "
            + "the repeat then returns the first answer instead of estimating the card a second time.")]
        [Optional] bool? fullCard,
        [Optional] string? requestId,
        CancellationToken cancellationToken)
    {
        await using var call = await BeginCallAsync("aiko_estimate_card", requestId, cancellationToken);
        if (call.Remembered is { } remembered)
        {
            return remembered;
        }

        var reference = new CardReference(GetProjectId(), cardId);
        var existing = await cards.FindAsync(reference, cancellationToken)
            ?? throw new KeyNotFoundException($"Card '{cardId}' was not found.");
        if (existing.Revision != expectedRevision)
        {
            throw new RevisionConflictException(
                $"card {GetProjectId()}/{cardId}",
                expectedRevision,
                existing.Revision);
        }

        var scores = ParseScores(criterionValues);
        if (scores is not null)
        {
            RefuseUnknownScores(
                scores,
                await settings.GetEffectivePriorityAsync(GetProjectId(), cancellationToken));
            if (replaceScores != true && existing.CriterionValues is { Count: > 0 } stored)
            {
                // A merge: the estimate says what changed, and what it does not mention stays as it was.
                var merged = new Dictionary<string, decimal>(stored, StringComparer.Ordinal);
                foreach (var (id, score) in scores)
                {
                    merged[id] = score;
                }

                scores = merged;
            }
        }

        var updated = existing with
        {
            // Absent means "leave it alone", which is why each field is only written when the caller sent it.
            Size = size is null ? existing.Size : string.IsNullOrWhiteSpace(size) ? null : size.Trim(),
            CriterionValues = scores is null ? existing.CriterionValues : scores,
            OwnPriority = ParseOwnPriority(ownPriority) ?? existing.OwnPriority,
            // The moment of the estimate is recorded only when criterion scores were written: the size alone
            // says nothing about how ready the card is, and the gate on a stage's completion reads the moment.
            Metadata = scores is null
                ? existing.Metadata
                : new Dictionary<string, string>(existing.Metadata, StringComparer.Ordinal)
                {
                    [Card.EstimatedAtMetadataKey] =
                        DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                },
            Revision = existing.Revision + 1
        };
        await cards.SaveAsync(updated, expectedRevision, cancellationToken);
        var answer = CardAnswer.For(
            updated, fullCard == true, "reference", "revision", "size", "criterionValues");
        await call.RememberAsync(answer, cancellationToken);
        return answer;
    }

    [McpServerTool(Name = "aiko_update_card", Title = "Update Aiko card")]
    [Description(
        "Updates an existing card using optimistic revision control. Does not change the stage: use aiko_move_card "
        + "for that. Pass projectId to update a linked project's card.")]
    public async Task<string> UpdateCardAsync(
        [Description("Card id.")]
        string cardId,
        [Description("Revision read by the caller. The saved revision becomes expectedRevision + 1.")]
        long expectedRevision,
        [Description("New title.")]
        string title,
        [Description("New own priority score.")]
        decimal ownPriority,
        [Description("Complete declared scope list.")]
        string[] declaredScopeFiles,
        [Description("Complete actual changed file list.")]
        string[] actualChangedFiles,
        [Description(
            "Size step from the project's size grid. Pass an empty string to clear it, or leave it out to "
            + "keep the card's current size.")]
        [Optional] string? size,
        [Description(
            "What the card is asked to do, or leave it out to keep the stored text. Pass an empty string to "
            + "clear it.")]
        [Optional] string? requirements,
        [Description(
            "The original request. Only a card still in the backlog accepts a change here, clearing included: "
            + "once work has started the request records what was asked and stays as it is.")]
        [Optional] string? request,
        [Description(
            "Why the description changed, so the card's discussion can say what the change came from. Leave it "
            + "out and the note is written without the quote.")]
        [Optional] string? requirementsReason,
        [Description("Who is writing, for example the agent adapter id; left out, the note is signed 'agent'.")]
        [Optional] string? author,
        [Description(
            "Update the card in this linked project instead of the current project, by its id or handle. Left "
            + "out, the card is updated in the current project.")]
        [Optional] string? projectId,
        [Description(
            "Set true only after the user agreed to the update, when the current project's policy is 'ask'.")]
        [Optional] bool? userConfirmed,
        [Optional] bool? fullCard,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ownPriority);
        var (current, target, cross) = await ResolveTargetAsync(projectId, cancellationToken);
        if (cross)
        {
            await EnsureCrossProjectWriteAsync(current, target, userConfirmed == true, cancellationToken);
        }

        var reference = new CardReference(target.Id, cardId);
        var existing = await cards.FindAsync(reference, cancellationToken)
            ?? throw new KeyNotFoundException($"Card '{cardId}' was not found.");

        var metadata = existing.Metadata;
        if (request is { } nextRequest)
        {
            // The request records what was asked for, so only the backlog may still correct it.
            if (Card.RefuseRequestChange(cardId, existing.StageId) is { } refusal)
            {
                throw new InvalidOperationException(refusal);
            }

            metadata = Card.WithText(metadata, Card.RequestMetadataKey, nextRequest);
        }

        var requirementsBefore = existing.Requirements;
        if (requirements is { } nextRequirements)
        {
            metadata = Card.WithText(metadata, Card.RequirementsMetadataKey, nextRequirements);
        }

        var updated = existing with
        {
            Title = title,
            Revision = expectedRevision + 1,
            OwnPriority = ownPriority,
            DeclaredScopeFiles = declaredScopeFiles,
            ActualChangedFiles = actualChangedFiles,
            // Absent means "leave it alone"; an empty string is how a caller clears the size.
            Size = size is null ? existing.Size : string.IsNullOrWhiteSpace(size) ? null : size.Trim(),
            // The card's two texts were already folded in above.
            Metadata = metadata
        };
        await cards.SaveAsync(updated, expectedRevision, cancellationToken);
        var origin = cross
            ? new CardOrigin(
                current.Id,
                null,
                string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
                DateTimeOffset.UtcNow)
            : null;
        await ExplainRequirementsChangeAsync(
            updated,
            requirementsBefore,
            requirementsReason,
            author,
            origin,
            cancellationToken);
        return CardAnswer.For(updated, fullCard == true, "reference", "revision", "title", "size", "ownPriority");
    }

    /// <summary>
    /// Records in the card's discussion why its requirements changed, when they actually did.
    /// </summary>
    /// <remarks>
    /// Best effort on purpose: the card is already saved when this runs, and failing the tool call over the note
    /// would only invite a retry that applies the same change twice.
    /// </remarks>
    private async ValueTask ExplainRequirementsChangeAsync(
        Card updated,
        string? before,
        string? reason,
        string? author,
        CardOrigin? origin,
        CancellationToken cancellationToken)
    {
        if (Card.RequirementsChangeNote(before, updated.Requirements, reason) is not { } note)
        {
            return;
        }

        try
        {
            await discussion.AppendAsync(
                updated.Reference,
                string.IsNullOrWhiteSpace(author) ? "agent" : author,
                note,
                origin,
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
    }

    [McpServerTool(Name = "aiko_move_card", Title = "Move Aiko card")]
    [Description(
        "Moves a card one stage forward in its workflow, or anywhere backwards, validating the stage against "
        + "the card kind; the revision goes up by one. Refused when the target is more than one stage ahead, "
        + "when the stage being left has an unfinished run, or when that stage was never run: start or complete "
        + "it first.")]
    public async Task<string> MoveCardAsync(
        [Description("Card id.")]
        string cardId,
        [Description("Target stage id.")]
        string stageId,
        [Description("Revision read by the caller. The saved revision becomes expectedRevision + 1.")]
        long expectedRevision,
        [Optional] bool? fullCard,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageId);
        var reference = new CardReference(GetProjectId(), cardId);
        var card = await cards.FindAsync(reference, cancellationToken)
            ?? throw new KeyNotFoundException($"Card '{cardId}' was not found.");
        if (card.Revision != expectedRevision)
        {
            throw new RevisionConflictException(
                $"card {GetProjectId()}/{cardId}",
                expectedRevision,
                card.Revision);
        }

        // A card in the archive is off the board and out of its pipeline: nothing about its position changes
        // until it is returned. Whether the caller is the board or an agent, the answer is the same rule.
        if (CardArchiving.RefuseWork(card) is { } archivedRefusal)
        {
            throw new InvalidOperationException(archivedRefusal);
        }

        var stages = await CardStageValidation.ReadStagesAsync(card, definitions, cancellationToken);
        var stage = CardStageValidation.FindValidStage(stages, card, stageId)
            ?? throw new ArgumentException(
                $"Stage '{stageId}' is not valid for card '{cardId}' workflow.",
                nameof(stageId));

        // The agent's path, and deliberately not the board's: an agent that can move a card from the backlog
        // straight to review can call a card done without running anything, while a person dragging a card
        // knows what they are doing - the REST move endpoint stays free for exactly that reason.
        var cardExecutions = await executions.ListAsync(reference, cancellationToken);
        var refusal = CardProgress.RefuseForwardMove(
            cardId,
            card.StageId,
            stage.Id,
            stages,
            cardExecutions
                .Select(execution => new StageRun(execution.StageId, execution.State))
                .ToArray());
        if (refusal is not null)
        {
            throw new InvalidOperationException(refusal);
        }

        var moved = card with { StageId = stage.Id, Revision = card.Revision + 1 };
        await cards.SaveAsync(moved, expectedRevision, cancellationToken);
        return CardAnswer.For(moved, fullCard == true, "reference", "revision", "stageId");
    }

    [McpServerTool(Name = "aiko_link_cards", Title = "Link Aiko cards")]
    [Description(
        "Creates a directed implements, parent-child or blocks edge, or a symmetric relates-to edge. Linking "
        + "cards that already have that edge returns the existing one instead of storing it twice. "
        + "aiko_unlink_cards takes a link back.")]
    public async Task<string> LinkCardsAsync(
        [Description("Source card id.")]
        string sourceCardId,
        [Description("Target card id.")]
        string targetCardId,
        [Description("Relation type: implements, parent-child, blocks or relates-to.")]
        string relationType,
        CancellationToken cancellationToken)
    {
        // The relation is built from the project's own id, not from the route value: an agent connects through
        // the readable handle, and a handle written into relations.json is a reference nothing else resolves.
        var project = await GetProjectAsync(cancellationToken);
        if (FindEdge(
                await relations.ListAsync(project.Id, cancellationToken),
                sourceCardId,
                targetCardId,
                relationType) is { } existing)
        {
            // A retry, or a second agent saying the same thing: the edge is there once, and saying it again
            // changes nothing.
            return JsonSerializer.Serialize(existing, ServerJsonContext.Default.CardRelation);
        }

        var relation = new CardRelation(
            Guid.CreateVersion7().ToString("N"),
            new CardReference(project.Id, sourceCardId),
            new CardReference(project.Id, targetCardId),
            relationType,
            DateTimeOffset.UtcNow);
        await relations.SaveAsync(relation, cancellationToken);
        return JsonSerializer.Serialize(relation, ServerJsonContext.Default.CardRelation);
    }

    [McpServerTool(Name = "aiko_unlink_cards", Title = "Unlink Aiko cards")]
    [Description(
        "Removes a link between two cards, by its id or by its source, target and type. Removing a blocks link "
        + "lets the card it held back be started. Naming a link that is not there is refused.")]
    public async Task<string> UnlinkCardsAsync(
        [Description("Id of the link to remove. Leave it out to name the link by its ends and type instead.")]
        [Optional] string? relationId,
        [Description("Source card id, when the link is named by its ends.")]
        [Optional] string? sourceCardId,
        [Description("Target card id, when the link is named by its ends.")]
        [Optional] string? targetCardId,
        [Description("Relation type, when the link is named by its ends: implements, parent-child, blocks or relates-to.")]
        [Optional] string? relationType,
        CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(cancellationToken);
        var stored = await relations.ListAsync(project.Id, cancellationToken);
        CardRelation? link;
        if (!string.IsNullOrWhiteSpace(relationId))
        {
            link = stored.FirstOrDefault(relation => StringComparer.Ordinal.Equals(relation.Id, relationId));
        }
        else if (!string.IsNullOrWhiteSpace(sourceCardId) &&
                 !string.IsNullOrWhiteSpace(targetCardId) &&
                 !string.IsNullOrWhiteSpace(relationType))
        {
            link = FindEdge(stored, sourceCardId, targetCardId, relationType);
        }
        else
        {
            throw new ArgumentException(
                "Name the link: its relationId, or its sourceCardId, targetCardId and relationType.");
        }

        if (link is null)
        {
            throw new KeyNotFoundException(
                "There is no such link. aiko_list_board lists the links the project has, with their ids.");
        }

        await relations.RemoveAsync(project.Id, link.Id, cancellationToken);
        return JsonSerializer.Serialize(link, ServerJsonContext.Default.CardRelation);
    }

    /// <summary>
    /// The stored edge between two cards of one type, if there is one. A relates-to edge has no direction, so
    /// it is found from either end.
    /// </summary>
    private static CardRelation? FindEdge(
        IReadOnlyList<CardRelation> stored,
        string sourceCardId,
        string targetCardId,
        string relationType) =>
        stored.FirstOrDefault(relation =>
            StringComparer.Ordinal.Equals(relation.Type, relationType) &&
            ((StringComparer.Ordinal.Equals(relation.Source.CardId, sourceCardId) &&
              StringComparer.Ordinal.Equals(relation.Target.CardId, targetCardId)) ||
             (StringComparer.Ordinal.Equals(relationType, RelationTypes.RelatesTo) &&
              StringComparer.Ordinal.Equals(relation.Source.CardId, targetCardId) &&
              StringComparer.Ordinal.Equals(relation.Target.CardId, sourceCardId))));

    [McpServerTool(Name = "aiko_take_card", Title = "Take Aiko card")]
    [Description(
        "Assigns the current card to an agent. Use before starting work when no board assignment exists.")]
    public async Task<string> TakeCardAsync(
        [Description("Card id.")]
        string cardId,
        [Description("Agent adapter id, for example claude-code or codex.")]
        string agentAdapterId,
        [Optional] bool? fullCard,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentAdapterId);
        var reference = new CardReference(GetProjectId(), cardId);
        var card = await cards.FindAsync(reference, cancellationToken)
            ?? throw new KeyNotFoundException($"Card '{cardId}' was not found.");
        var metadata = new Dictionary<string, string>(card.Metadata, StringComparer.Ordinal)
        {
            ["assignedAgentAdapterId"] = agentAdapterId,
            ["assignmentUpdatedAt"] = DateTimeOffset.UtcNow.ToString("O")
        };
        var updated = card with
        {
            Revision = card.Revision + 1,
            Metadata = metadata
        };
        await cards.SaveAsync(updated, card.Revision, cancellationToken);
        return CardAnswer.For(updated, fullCard == true, "reference", "revision");
    }

    [McpServerTool(Name = "aiko_start_linked_stage", Title = "Start a stage in a linked project")]
    [Description(
        "Starts a stage of a card in a linked project, so work found here runs where it belongs. The current "
        + "project must link to the target, and the current project's cross-project policy decides: deny "
        + "refuses, ask needs userConfirmed=true, allow starts. The target project's launch mode applies - the "
        + "agent starts only when that project says automatic, and waits for the user when it says so. Name "
        + "agentInstanceId to run a configured instance there; left out, the stage's default adapter, or the "
        + "first enabled instance, is used. The target card's feed records where the request came from.")]
    public async Task<string> StartLinkedStageAsync(
        [Description("Target project id or handle.")]
        string projectId,
        [Description("Card id in the target project.")]
        string cardId,
        [Description("Stage id to run; left out, the stage the card is in now.")]
        string? stageId = null,
        [Description("Agent adapter id in the target project; left out, the stage's default adapter.")]
        string? agentAdapterId = null,
        [Description("Configured agent instance id in the target project, when the agent runs as one.")]
        string? agentInstanceId = null,
        [Description(
            "Set true only after the user agreed to the run, when the current project's policy is 'ask'.")]
        bool userConfirmed = false,
        [Description("The card in this project the request came from, recorded on the target's feed.")]
        string? originCardId = null,
        [Description(
            "The adapter that asked for the run, recorded on the target's feed; left out, 'agent'.")]
        string? requestedBy = null,
        [Description(
            "Idempotency key for this call. Pass the same value when repeating a call whose answer was lost: "
            + "the repeat then returns the first answer instead of starting the run again.")]
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cardId);
        await using var call = await BeginCallAsync("aiko_start_linked_stage", requestId, cancellationToken);
        if (call.Remembered is { } remembered)
        {
            return remembered;
        }

        var (current, target, cross) = await ResolveTargetAsync(projectId, cancellationToken);
        if (!cross)
        {
            throw new InvalidOperationException(
                $"'{target.Handle}' is the current project: start a stage here with aiko_start_stage.");
        }

        await EnsureCrossProjectWriteAsync(current, target, userConfirmed, cancellationToken);

        var reference = new CardReference(target.Id, cardId.Trim());
        var card = await cards.FindAsync(reference, cancellationToken)
            ?? throw new KeyNotFoundException(
                $"Card '{cardId}' was not found in project {target.Handle}.");
        var blockedBy = await blockers.UnfinishedAsync(reference, cancellationToken);
        if (CardBlocking.RefuseStart(card.Reference.CardId, blockedBy) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        var stage = string.IsNullOrWhiteSpace(stageId) ? card.StageId : stageId.Trim();
        var stageDefinition = await FindStageAsync(target.Id, card.WorkflowId, stage, cancellationToken);
        if (stageDefinition is null)
        {
            throw new ArgumentException(
                $"'{stage}' is not a stage of the '{card.WorkflowId}' pipeline card "
                + $"'{card.Reference.CardId}' follows in project {target.Handle}.",
                nameof(stageId));
        }

        // The note in the target's feed says which of the three outcomes happened, and it is the note -
        // not a second record - that lets a later reader see where the request came from.
        var mode = stageDefinition.AgentLaunchMode
            ?? (await settings.GetEffectiveLaunchAsync(target.Id, cancellationToken)).AgentLaunchMode;
        var agent = await ResolveLinkedAgentAsync(
            target,
            stageDefinition,
            agentAdapterId,
            agentInstanceId,
            mode,
            cancellationToken);
        var execution = await launches.StartAsync(
            reference,
            stage,
            agent.AdapterId ?? agent.Id,
            agent.Id,
            cancellationToken);

        var updated = await cards.FindAsync(reference, cancellationToken);
        var answer = JsonNode.Parse(SerializeExecution(execution))!.AsObject();
        answer["cardRevision"] = updated?.Revision;
        answer["cardStageId"] = updated?.StageId;
        var serialized = answer.ToJsonString();

        await RecordLinkedStartAsync(
            reference,
            current,
            execution,
            agent,
            mode,
            originCardId,
            requestedBy,
            cancellationToken);

        await call.RememberAsync(serialized, cancellationToken);
        return serialized;
    }

    [McpServerTool(Name = "aiko_add_comment", Title = "Comment on an Aiko card")]
    [Description(
        "Appends a note to a card's discussion, which is the feed its page shows. Post the outcome of a stage "
        + "here - what was done, what was left. Pass projectId to leave the note in a linked project's card: "
        + "the cross-project policy then decides whether the write is allowed.")]
    public async Task<string> AddCommentAsync(
        [Description("Card id.")]
        string cardId,
        [Description("The note itself.")]
        string body,
        [Description(
            "Who is writing, for example the agent adapter id; left out, the note is signed 'agent'.")]
        string? author,
        [Description(
            "Write the note into this linked project's card instead of the current project, by its id or "
            + "handle. Left out, the note goes to the current project.")]
        string? projectId = null,
        [Description(
            "The card in the current project this note answers, recorded on a cross-project note so the "
            + "neighbour's feed shows where the reply came from. Only used together with projectId.")]
        string? originCardId = null,
        [Description(
            "Set true only after the user agreed to the note, when the current project's policy is 'ask'.")]
        bool userConfirmed = false,
        [Description(
            "Answer with the whole comment instead of the compact one. Left out, the answer is the note's id "
            + "and its timestamp - the body is what the caller just sent, and aiko_list_comments reads it back.")]
        bool? fullComment = null,
        [Description(
            "Idempotency key for this call. Pass the same value when repeating a call whose answer was lost: "
            + "the repeat then returns the first note instead of writing a second one.")]
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        await using var call = await BeginCallAsync("aiko_add_comment", requestId, cancellationToken);
        if (call.Remembered is { } remembered)
        {
            return remembered;
        }
        var (current, target, cross) = await ResolveTargetAsync(projectId, cancellationToken);
        CardOrigin? origin = null;
        if (cross)
        {
            await EnsureCrossProjectWriteAsync(current, target, userConfirmed, cancellationToken);
            origin = new CardOrigin(
                current.Id,
                originCardId,
                string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
                DateTimeOffset.UtcNow);
        }

        var comment = await discussion.AppendAsync(
            new CardReference(target.Id, cardId),
            string.IsNullOrWhiteSpace(author) ? "agent" : author,
            body,
            origin,
            cancellationToken);
        var answer = fullComment == true
            ? JsonSerializer.Serialize(comment, ServerJsonContext.Default.CardComment)
            : new JsonObject { ["id"] = comment.Id, ["createdAtUtc"] = comment.CreatedAtUtc }.ToJsonString();
        await call.RememberAsync(answer, cancellationToken);
        return answer;
    }

    [McpServerTool(Name = "aiko_list_comments", Title = "Read an Aiko card discussion")]
    [Description(
        "Reads a card's discussion, oldest first, so an agent can see what was already said about the card "
        + "before adding to it.")]
    public async Task<string> ListCommentsAsync(
        [Description("Card id.")]
        string cardId,
        [Description(
            "Read the feed of this linked project's card instead of the current project, by its id or "
            + "handle. Left out, the current project's card is read.")]
        string? projectId = null,
        CancellationToken cancellationToken = default)
    {
        var (_, target, _) = await ResolveTargetAsync(projectId, cancellationToken);
        var comments = await discussion.ListAsync(
            new CardReference(target.Id, cardId),
            cancellationToken);
        return JsonSerializer.Serialize(
            comments,
            ServerJsonContext.Default.IReadOnlyListCardComment);
    }

    /// <summary>
    /// Resolves the project a read or a note targets: the project this tool's route names when no other is
    /// asked for, or a linked neighbour otherwise. A project this one is not linked to is refused, so an
    /// agent only reaches a neighbour the project declared with a link.
    /// </summary>
    /// <remarks>
    /// The neighbour is read and written through the same stores as this project - the daemon knows every
    /// registered project - so nothing is opened from the neighbour's <c>.aiko</c> directory by hand.
    /// </remarks>
    private async ValueTask<(RegisteredProject Current, RegisteredProject Target, bool Cross)> ResolveTargetAsync(
        string? projectId,
        CancellationToken cancellationToken)
    {
        var current = await GetProjectAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return (current, current, false);
        }

        var target = await ProjectCatalog.FindAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {projectId}");
        if (StringComparer.Ordinal.Equals(target.Id, current.Id))
        {
            return (current, current, false);
        }

        var linked = await links.ListAsync(current.Id, cancellationToken);
        var isLinked = linked.Any(link =>
            StringComparer.OrdinalIgnoreCase.Equals(link.ProjectId, target.Id) ||
            StringComparer.OrdinalIgnoreCase.Equals(link.Handle, target.Handle));
        if (!isLinked)
        {
            throw new InvalidOperationException(
                $"Project {current.Handle} is not linked to {target.Handle}: link it first with "
                + "aiko_link_project.");
        }

        return (current, target, true);
    }

    /// <summary>
    /// Applies this project's cross-project write policy before a note is written into a neighbour: the same
    /// reading <c>aiko_create_card_in_project</c> applies to a card. The sending project decides - it may
    /// refuse, ask the user first, or allow - and the target configures nothing here.
    /// </summary>
    private async ValueTask EnsureCrossProjectWriteAsync(
        RegisteredProject source,
        RegisteredProject target,
        bool userConfirmed,
        CancellationToken cancellationToken)
    {
        var policy = await settings.GetEffectiveCrossProjectAsync(source.Id, cancellationToken);
        if (policy.Targets.Count > 0 &&
            !policy.Targets.Contains(target.Id, StringComparer.OrdinalIgnoreCase) &&
            !policy.Targets.Contains(target.Handle, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Project {source.Handle} does not allow writing to {target.Handle}: the target is not in its "
                + "cross-project list.");
        }

        switch (policy.WritePolicy)
        {
            case CrossProjectWritePolicy.Deny:
                throw new InvalidOperationException(
                    $"Cross-project writing is denied by project {source.Handle}: {target.Handle} cannot be "
                    + "changed this way.");
            case CrossProjectWritePolicy.Ask when !userConfirmed:
                throw new InvalidOperationException(
                    $"Project {source.Handle} asks before writing to {target.Handle}: ask the user, then call "
                    + "again with userConfirmed=true.");
        }
    }

    /// <summary>
    /// The stage a linked start names in the card's own pipeline, or null when the workflow does not have it.
    /// </summary>
    private async ValueTask<StageDefinition?> FindStageAsync(
        string projectId,
        string workflowId,
        string stageId,
        CancellationToken cancellationToken)
    {
        var definition = await definitions.ReadAsync(projectId, cancellationToken);
        var workflow = definition.Workflows.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, workflowId));
        return workflow?.Stages.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, stageId));
    }

    /// <summary>
    /// Chooses the agent a linked start runs with in the target project: the named instance, the named
    /// adapter's first enabled instance, the stage's default adapter, or the project's first enabled
    /// instance. An automatic or confirming project prefers an agent Aiko can start over ACP.
    /// </summary>
    private async ValueTask<EffectiveAgentConfig> ResolveLinkedAgentAsync(
        RegisteredProject target,
        StageDefinition stage,
        string? agentAdapterId,
        string? agentInstanceId,
        AgentLaunchMode mode,
        CancellationToken cancellationToken)
    {
        EffectiveAgentConfig? agent;
        if (!string.IsNullOrWhiteSpace(agentInstanceId))
        {
            agent = await agents.GetEffectiveAsync(target.Id, agentInstanceId.Trim(), cancellationToken);
            if (!string.IsNullOrWhiteSpace(agentAdapterId) && !MatchesAdapter(agent, agentAdapterId.Trim()))
            {
                throw new ArgumentException(
                    $"Instance '{agent.Id}' belongs to adapter '{agent.AdapterId ?? agent.Id}', not "
                    + $"'{agentAdapterId.Trim()}'.",
                    nameof(agentAdapterId));
            }
        }
        else
        {
            var candidates = (await agents.ListEffectiveAsync(target.Id, cancellationToken))
                .Where(candidate => candidate.Enabled)
                .ToArray();
            var wanted = string.IsNullOrWhiteSpace(agentAdapterId)
                ? stage.DefaultAgentAdapterId
                : agentAdapterId.Trim();
            agent = wanted is null
                ? ChooseAgent(candidates, mode)
                : ChooseAgent(
                    [.. candidates.Where(candidate => MatchesAdapter(candidate, wanted))],
                    mode);
            if (agent is null && wanted is not null)
            {
                throw new InvalidOperationException(
                    $"Project {target.Handle} has no enabled agent configuration for '{wanted}'.");
            }
        }

        if (agent is null)
        {
            throw new InvalidOperationException(
                $"Project {target.Handle} has no enabled agent to run stage '{stage.Id}': name one with "
                + "agentAdapterId or agentInstanceId.");
        }

        if (!agent.Enabled)
        {
            throw new InvalidOperationException(
                $"Agent '{agent.Id}' is disabled in project {target.Handle}.");
        }

        var adapterId = agent.AdapterId ?? agent.Id;
        if (!stage.Allows(adapterId))
        {
            var allowed = stage.AllowedAgents
                .Prepend(stage.DefaultAgentAdapterId)
                .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
                .Distinct(StringComparer.Ordinal);
            throw new InvalidOperationException(
                $"stage '{stage.Id}' is run by {string.Join(", ", allowed)} only, so '{adapterId}' cannot "
                + "start it. Name one of them, or change the stage's agents in the workflow.");
        }

        return agent;
    }

    /// <summary>
    /// The highest-priority candidate, preferring one Aiko can start when the run is not manual. A project
    /// whose agents cannot be started still falls back to its configured one, so the refusal comes from the
    /// launch service with the mode in it.
    /// </summary>
    private static EffectiveAgentConfig? ChooseAgent(
        IReadOnlyList<EffectiveAgentConfig> candidates,
        AgentLaunchMode mode)
    {
        IReadOnlyList<EffectiveAgentConfig> preferred = mode is AgentLaunchMode.Manual
            ? candidates
            : [.. candidates.Where(candidate => candidate.CanLaunchAcp)];
        return (preferred.Count > 0 ? preferred : candidates)
            .OrderByDescending(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static bool MatchesAdapter(EffectiveAgentConfig agent, string adapterId) =>
        StringComparer.OrdinalIgnoreCase.Equals(agent.AdapterId, adapterId) ||
        StringComparer.OrdinalIgnoreCase.Equals(agent.Id, adapterId);

    /// <summary>
    /// Leaves the provenance of a linked start in the target card's feed, with the project and agent that
    /// asked for it. Best effort after the run is open: a feed that cannot take the note must not turn a
    /// start into a failure the caller would retry.
    /// </summary>
    private async ValueTask RecordLinkedStartAsync(
        CardReference reference,
        RegisteredProject source,
        StageExecution execution,
        EffectiveAgentConfig agent,
        AgentLaunchMode mode,
        string? originCardId,
        string? requestedBy,
        CancellationToken cancellationToken)
    {
        var attempt = execution.CurrentAttempt;
        var agentName = attempt?.AgentInstanceId is { Length: > 0 } instance &&
                        !StringComparer.OrdinalIgnoreCase.Equals(instance, agent.Id)
            ? instance
            : Display(agent);
        var job = execution.State switch
        {
            StageExecutionState.WaitingForUser =>
                $"opened a run for {agentName} that waits for the user's confirmation",
            _ when mode is AgentLaunchMode.Automatic => $"started {agentName}",
            _ => $"recorded the run for {agentName}; this project's launch mode is manual"
        };
        var originNote = string.IsNullOrWhiteSpace(originCardId)
            ? $"project {source.Handle}"
            : $"project {source.Handle}, card {originCardId.Trim()}";
        var body =
            $"Aiko {job} for stage '{execution.StageId}' at the request of {originNote}. "
            + $"Execution {execution.Id} is {execution.State}.";
        try
        {
            await discussion.AppendAsync(
                reference,
                string.IsNullOrWhiteSpace(requestedBy) ? "agent" : requestedBy.Trim(),
                body,
                new CardOrigin(
                    source.Id,
                    string.IsNullOrWhiteSpace(originCardId) ? null : originCardId.Trim(),
                    string.IsNullOrWhiteSpace(requestedBy) ? null : requestedBy.Trim(),
                    DateTimeOffset.UtcNow),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The run is already open; see the summary.
        }
    }

    private static string Display(EffectiveAgentConfig agent) =>
        agent.DisplayName is { Length: > 0 } name ? name : agent.Id;

    /// <summary>
    /// Reads the estimate's <c>criterionId=score</c> entries into the dictionary a card stores, or null when
    /// the caller sent none - which leaves the stored scores untouched.
    /// </summary>
    /// <remarks>
    /// The MCP tool takes text rather than a JSON object because the daemon's MCP serializer is
    /// source-generated and carries no type info for a <see cref="Dictionary{TKey,TValue}"/>; a flat list of
    /// pairs is what it can marshal, and it stays readable in a tool-call transcript.
    /// </remarks>
    private static Dictionary<string, decimal>? ParseScores(string[]? entries)
    {
        if (entries is not { Length: > 0 })
        {
            return null;
        }

        var scores = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var separator = entry.IndexOf('=');
            if (separator <= 0 || separator == entry.Length - 1)
            {
                throw new ArgumentException(
                    $"'{entry}' is not a criterion score; expected \"criterionId=score\".",
                    nameof(entries));
            }

            var id = entry[..separator].Trim();
            if (!decimal.TryParse(
                    entry[(separator + 1)..].Trim(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out var score))
            {
                throw new ArgumentException($"'{entry}' has no readable score.", nameof(entries));
            }

            scores[id] = score;
        }

        return scores;
    }

    /// <summary>Reads an optional decimal the caller sent as text, or null when it sent none.</summary>
    /// <summary>
    /// Refuses a score the project could not use: one for a criterion it does not define - a misspelt id
    /// would otherwise be stored, count for nothing and still satisfy the stage gate - or one outside the
    /// criterion's range. The refusal lists what the project does accept, so the agent can correct itself.
    /// </summary>
    private static void RefuseUnknownScores(
        IReadOnlyDictionary<string, decimal> scores,
        PrioritySettings priority)
    {
        var known = priority.Criteria.ToDictionary(criterion => criterion.Id, StringComparer.Ordinal);
        foreach (var (id, score) in scores)
        {
            if (!known.TryGetValue(id, out var criterion))
            {
                throw new ArgumentException(
                    known.Count == 0
                        ? $"This project defines no priority criteria, so '{id}' cannot be scored."
                        : $"This project has no priority criterion '{id}'. Its criteria are: "
                            + string.Join(", ", priority.Criteria.Select(item => item.Id)) + ".");
            }

            if (score < criterion.Minimum || score > criterion.Maximum)
            {
                throw new ArgumentException(
                    $"'{id}' takes a score in {Number(criterion.Minimum)}..{Number(criterion.Maximum)}, "
                    + $"not {Number(score)}.");
            }
        }

        static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static decimal? ParseOwnPriority(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : decimal.TryParse(
                value.Trim(),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var priority)
                ? priority >= 0m
                    ? priority
                    : throw new ArgumentException($"A priority cannot be negative: {value}.", nameof(value))
                : throw new ArgumentException($"'{value}' is not a priority.", nameof(value));

    [McpServerTool(Name = "aiko_archive_card", Title = "Put an Aiko card into the archive")]
    [Description(
        "Puts a card away: it leaves the board, the queue and the metrics, and nothing is deleted - the feed, "
        + "artifacts, runs, scores and relations stay. Only a card that reached the end of its pipeline may be "
        + "put away; the refusal says what is in the way. aiko_restore_card brings it back.")]
    public async Task<string> ArchiveCardAsync(
        [Description("Card id, for example TASK-001.")]
        string cardId,
        [Description("Revision the card was read at, so a card changed meanwhile is not overwritten.")]
        long expectedRevision,
        [Optional] bool? fullCard,
        CancellationToken cancellationToken)
    {
        var card = await cards.FindAsync(new CardReference(GetProjectId(), cardId), cancellationToken);
        if (card is null)
        {
            return $"Card '{cardId}' was not found.";
        }

        if (card.Revision != expectedRevision)
        {
            return $"Card '{cardId}' changed while you were reading it: you hold revision {expectedRevision} "
                + $"and it is at {card.Revision}. Read it again with aiko_get_card and repeat the archive.";
        }

        if (await RefuseArchiveAsync(card, cancellationToken) is { } refusal)
        {
            return refusal;
        }

        return await SaveArchiveAsync(card, archived: true, fullCard == true, cancellationToken);
    }

    [McpServerTool(Name = "aiko_restore_card", Title = "Return an Aiko card from the archive")]
    [Description(
        "Brings a card in the archive back to the board with the stage, feed, runs, scores and relations it "
        + "had. A card that is not in the archive is left untouched and the answer says so.")]
    public async Task<string> RestoreCardAsync(
        [Description("Card id, for example TASK-001.")]
        string cardId,
        [Description("Revision the card was read at, so a card changed meanwhile is not overwritten.")]
        long expectedRevision,
        [Optional] bool? fullCard,
        CancellationToken cancellationToken)
    {
        var card = await cards.FindAsync(new CardReference(GetProjectId(), cardId), cancellationToken);
        if (card is null)
        {
            return $"Card '{cardId}' was not found.";
        }

        if (card.Revision != expectedRevision)
        {
            return $"Card '{cardId}' changed while you were reading it: you hold revision {expectedRevision} "
                + $"and it is at {card.Revision}. Read it again with aiko_get_card and repeat the restore.";
        }

        if (!card.IsArchived)
        {
            return $"Card '{cardId}' is not in the archive: it is on the board already, in stage "
                + $"'{card.StageId}'. Nothing was changed.";
        }

        return await SaveArchiveAsync(card, archived: false, fullCard == true, cancellationToken);
    }

    /// <summary>
    /// Why the card may not be put into the archive, or null when it may.
    /// </summary>
    /// <remarks>
    /// The rule lives in <see cref="CardArchiving"/>; what is assembled here is the data it judges - the card's
    /// workflow and the latest run of each of its stages. A run whose state cannot be read is left out rather
    /// than guessed at: the card then has no known run for that stage, which reads as "not finished" and refuses
    /// the archive. Guessing the other way would take a card off the board on the strength of a defect.
    /// </remarks>
    private async ValueTask<string?> RefuseArchiveAsync(Card card, CancellationToken cancellationToken)
    {
        var definition = await definitions.ReadAsync(card.Reference.ProjectId, cancellationToken);
        var workflow = definition.Workflows.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, card.WorkflowId));

        var runs = new List<StageRun>();
        foreach (var run in await executions.ReadStageRunsAsync(card.Reference.ProjectId, cancellationToken))
        {
            if (StringComparer.Ordinal.Equals(run.CardId, card.Reference.CardId) &&
                run.StateValue is { } state)
            {
                runs.Add(new StageRun(run.StageId, state));
            }
        }

        return CardArchiving.Refuse(card, workflow, runs);
    }

    /// <summary>Writes the archive mark, or removes it, and answers with the card as it now is.</summary>
    private async ValueTask<string> SaveArchiveAsync(
        Card card,
        bool archived,
        bool fullCard,
        CancellationToken cancellationToken)
    {
        var updated = card with
        {
            Metadata = Card.WithArchivedAt(card.Metadata, archived ? DateTimeOffset.UtcNow : null),
            Revision = card.Revision + 1
        };
        await cards.SaveAsync(updated, card.Revision, cancellationToken);
        return CardAnswer.For(updated, fullCard, "reference", "revision");
    }

    [McpServerTool(Name = "aiko_get_card_artifact", Title = "Read an Aiko card artifact")]
    [Description(
        "Reads one Markdown artifact of a card - issue.md, analysis.md, implementation.md and the rest - by the "
        + "relative path aiko_get_card listed. Read them this way rather than opening a file under .aiko: the "
        + "store confines the path to the card's own directory.")]
    public async Task<string> GetCardArtifactAsync(
        [Description("Card id, for example TASK-001.")]
        string cardId,
        [Description("Relative path of the artifact, as aiko_get_card lists it, for example analysis.md.")]
        string path,
        CancellationToken cancellationToken = default)
    {
        var document = await artifacts.ReadAsync(
            new CardReference(GetProjectId(), cardId),
            path,
            cancellationToken);
        return document is null
            ? $"Card '{cardId}' has no artifact '{path}'."
            : JsonSerializer.Serialize(document, ServerJsonContext.Default.CardArtifactDocument);
    }

    [McpServerTool(Name = "aiko_save_card_artifact", Title = "Write an Aiko card artifact")]
    [Description(
        "Writes one Markdown artifact of a card - the analysis.md a stage asks for, its implementation.md, its "
        + "issue.md - instead of writing a file under .aiko by hand. Pass the version that "
        + "aiko_get_card_artifact returned, so a document a person edited is not overwritten silently; leave it "
        + "out only when creating a new one.")]
    public async Task<string> SaveCardArtifactAsync(
        [Description("Card id, for example TASK-001.")]
        string cardId,
        [Description("Relative path of the artifact, for example analysis.md.")]
        string path,
        [Description("Complete Markdown content of the document.")]
        string content,
        [Description("Version read with aiko_get_card_artifact, or null when creating a new document.")]
        string? expectedVersion = null,
        [Description(
            "Answer with the whole document instead of the compact one. Left out, the answer is the path and "
            + "the new version. aiko_get_card_artifact reads the document back.")]
        bool? fullDocument = null,
        [Description(
            "Idempotency key for this call. Pass the same value when repeating a call whose answer was lost: "
            + "the repeat then returns the first answer instead of writing the document a second time.")]
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        await using var call = await BeginCallAsync("aiko_save_card_artifact", requestId, cancellationToken);
        if (call.Remembered is { } remembered)
        {
            return remembered;
        }

        var document = await artifacts.SaveAsync(
            new CardReference(GetProjectId(), cardId),
            path,
            content,
            expectedVersion,
            cancellationToken);
        var answer = fullDocument == true
            ? JsonSerializer.Serialize(document, ServerJsonContext.Default.CardArtifactDocument)
            : new JsonObject { ["path"] = document.Path, ["version"] = document.Version }.ToJsonString();
        await call.RememberAsync(answer, cancellationToken);
        return answer;
    }
}
