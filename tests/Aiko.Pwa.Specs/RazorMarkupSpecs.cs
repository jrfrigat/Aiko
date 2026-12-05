using Aiko.Domain.Cards;
using Aiko.Domain.Workflow;
using Aiko.Pwa.Layout;
using Aiko.Pwa.Services;
using Flare.Components;
#if AIKO_LOCAL_FLARE
using System.Reflection;
#endif
using System.Text.RegularExpressions;
using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// Guards the Razor markup itself. Razor treats text shaped like an email address as plain text, so an
/// expression written straight after a word renders literally: `v@State.System.Version` shipped in
/// v0.3.0 as the version tag in the top bar, and nothing else in the build notices - the page compiles,
/// it just displays source code to the user.
/// </summary>
public sealed class RazorMarkupSpecs
{
    // A word character immediately followed by @ and an identifier. Razor's email heuristic wins in that
    // shape, so the expression is never evaluated.
    private static readonly Regex EmailShapedExpression =
        new(@"[A-Za-z0-9_]@[A-Za-z_]", RegexOptions.Compiled);

    // Razor comments never render, and they are exactly where this pattern gets explained.
    private static readonly Regex RazorComment =
        new(@"@\*.*?\*@", RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void No_razor_expression_is_written_where_razor_reads_an_email_address()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(FindRepositoryRoot(), "src", "Aiko.Pwa"),
                     "*.razor",
                     SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            // Comments are blanked rather than removed so the reported line numbers stay right.
            var text = RazorComment.Replace(
                File.ReadAllText(file),
                match => new string('\n', match.Value.Count(character => character == '\n')));
            var lines = text.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                if (EmailShapedExpression.IsMatch(lines[index]))
                {
                    offenders.Add($"{file}:{index + 1}: {lines[index].Trim()}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Razor reads these as email-looking text and renders them literally; write the expression as " +
            "@($\"...{value}\") instead:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Card_tab_captions_count_what_the_page_loaded_and_always_show_the_number()
    {
        var path = Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Pages", "CardInspector.razor");
        var text = File.ReadAllText(path);

        // One formatter for all three captions, so a count reads the same wherever it is printed.
        Assert.Equal(3, Regex.Matches(text, @"DisplayFormat\.Counted\(").Count);

        // A zero is printed like any other number: the discussion caption used to branch on it and leave the
        // number out. (The panel itself may still branch - an empty feed needs its own words.)
        var discussionCaption = Regex.Match(text, @"private string DiscussionTabLabel =>(?<body>[^;]*);");
        Assert.True(discussionCaption.Success, "The discussion caption should stay a one-expression property.");
        Assert.Contains(
            "DisplayFormat.Counted(",
            discussionCaption.Groups["body"].Value,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Count == 0",
            discussionCaption.Groups["body"].Value,
            StringComparison.Ordinal);

        // The counts come from what the page loaded, not from the tab the user opened - switching tabs only
        // remembers the index, which is why the numbers used to appear "after visiting the tab".
        var switched = Regex.Match(text, @"private void OnActiveTabChanged\(int index\) =>(?<body>[^;]*);");
        Assert.True(switched.Success, "OnActiveTabChanged should stay a one-liner that records the index.");
        Assert.DoesNotContain("Load", switched.Groups["body"].Value, StringComparison.Ordinal);

        // Flare draws the tab bar from its children's labels before it diffs those children, so the captions of
        // a changed count need one extra pass to reach the bar - the page asks for it explicitly.
        Assert.Contains("protected override void OnAfterRender(bool firstRender)", text, StringComparison.Ordinal);
        Assert.Contains("TabCountsSignature", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Card_texts_are_behind_three_tabs_with_stable_field_names()
    {
        var path = Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Pages", "CardInspector.razor");
        var text = File.ReadAllText(path);

        // One bar of three text tabs, each labelled from the resources: the card's prose had grown into three
        // long editors stacked on top of each other, and a tab nobody can reach is a field that does not exist.
        Assert.Contains(
            "<FlareTabs Variant=\"TabsVariant.Outlined\" ActiveIndex=\"_textTab\" ActiveIndexChanged=\"OnTextTabChanged\">",
            text,
            StringComparison.Ordinal);
        Assert.Contains("<FlareTab Label=\"@Loc.Get(\"Request\")\">", text, StringComparison.Ordinal);
        Assert.Contains("<FlareTab Label=\"@Loc.Get(\"Requirements\")\">", text, StringComparison.Ordinal);
        Assert.Contains("<FlareTab Label=\"@Loc.Get(\"DeclaredScope\")\">", text, StringComparison.Ordinal);

        // The editors keep the names they were copied into the form under; the request is the one that is new.
        Assert.Contains("{Card.Reference.CardId}.request", text, StringComparison.Ordinal);
        Assert.Contains("{Card.Reference.CardId}.requirements", text, StringComparison.Ordinal);
        Assert.Contains("{Card.Reference.CardId}.scope", text, StringComparison.Ordinal);

        // What was typed lives in the page's fields, not in the tab, so switching tabs cannot drop it ...
        Assert.Contains("Value=\"@_request\"", text, StringComparison.Ordinal);
        Assert.Contains("Value=\"@_requirements\"", text, StringComparison.Ordinal);
        // The form is filled from the card's values through the baseline an edit is measured against.
        Assert.Contains("_request = _baseline.Request;", text, StringComparison.Ordinal);
        Assert.Contains("Card.Request,", text, StringComparison.Ordinal);

        // ... and saving sends all three texts, the request included - a tab whose content the save drops would
        // be decoration.
        Assert.Contains("CriterionPayload, _requirements, _request)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Code_changes_open_file_by_file_behind_a_toggle()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The diff is a list of collapsible panels, one per file, and several may stand open at once: a card
        // that touched a dozen files used to print every patch in one unbroken run of text.
        Assert.Contains("<FlareAccordion AllowMultiple=\"true\"", text, StringComparison.Ordinal);
        Assert.Contains("<FlareAccordionPanel Expanded=\"@expanded\"", text, StringComparison.Ordinal);
        Assert.Contains(
            "ExpandedChanged=\"@(value => SetFileExpanded(entry.Path, value))\"",
            text,
            StringComparison.Ordinal);

        // The toggle's header is the file's own row - its path and what the patch does to it ...
        Assert.Contains("class=\"aiko-diff__file\"", text, StringComparison.Ordinal);
        Assert.Contains("class=\"aiko-diff__path\"", text, StringComparison.Ordinal);

        // ... and the patch stands inside the panel, drawn only while that file is open. The wall of text is
        // not merely hidden: a collapsed file renders nothing.
        Assert.Contains("@if (expanded && entry.Patch is { Length: > 0 } patch)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("@if (entry.Patch is", text, StringComparison.Ordinal);
        Assert.Contains("aiko-diff__line aiko-diff__line--@DiffLineKind(text)", text, StringComparison.Ordinal);

        // Which files are open lives on the page, keyed by path, so opening one cannot close another and the
        // panel's own re-render cannot fold the patch being read.
        Assert.Contains("private readonly HashSet<string> _expandedFiles", text, StringComparison.Ordinal);
        Assert.Contains("_expandedFiles.Add(path);", text, StringComparison.Ordinal);

        // The row is laid out by the cockpit's own stylesheet, which is the only place that sees the header
        // button Flare draws around it.
        var css = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "wwwroot", "css", "app.css"));
        Assert.Contains(".aiko-diff__file {", css, StringComparison.Ordinal);
        Assert.Contains(".aiko-diff__path {", css, StringComparison.Ordinal);
    }

    [Fact]
    public void A_card_reported_from_another_project_shows_where_it_came_from()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The block exists and is driven by the domain's own provenance: a card that came from nowhere
        // renders nothing, so the panel is a fact about the card rather than a permanent fixture.
        Assert.Contains("@if (Card.Origin is { } origin)", text, StringComparison.Ordinal);

        // The source project is matched by its immutable id: that is what the card stores, while every
        // link the UI builds carries the readable handle.
        Assert.Contains(
            "StringComparer.Ordinal.Equals(project.Id, origin.ProjectId)",
            text,
            StringComparison.Ordinal);

        // A link to the originating card needs both halves - a registered project and a named source card -
        // and without either the block states the project and links nowhere. A route built from a handle
        // that does not exist would be a page nobody can open.
        Assert.Contains(
            "Card.Origin is { CardId: { Length: > 0 } originCardId } && OriginProject is { } project",
            text,
            StringComparison.Ordinal);
        Assert.Contains("@if (OriginCardHref is { Length: > 0 } originHref)", text, StringComparison.Ordinal);
        // The address comes from the one helper that speaks handles, with the project's readable handle and
        // the source card's id - never with the id the card's own reference stores.
        Assert.Contains("ProjectRoutes.Card(project.Handle, originCardId)", text, StringComparison.Ordinal);

        // The captions are keys, and both languages carry them - a block that reads English on a Russian
        // screen is the failure this pair of assertions exists to catch.
        Assert.Contains("Loc.Get(\"CardOriginTitle\")", text, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"CardOriginTag\")", text, StringComparison.Ordinal);
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            Assert.Contains("name=\"CardOriginTitle\"", resx, StringComparison.Ordinal);
            Assert.Contains("name=\"CardOriginTag\"", resx, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_note_left_from_another_project_shows_where_it_came_from()
    {
        var root = FindRepositoryRoot();
        var cardPage = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // A cross-project note is drawn with its origin: the feed carries the reply's provenance, not only
        // its text, so a neighbour's note cannot read as this project's own.
        Assert.Contains("@if (note.Origin is { } commentOrigin)", cardPage, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"CommentOriginTag\")", cardPage, StringComparison.Ordinal);
        // A link needs both halves - a registered project and a named source card -, exactly as the card's
        // own origin block does.
        Assert.Contains(
            "CommentOriginHref(commentOrigin) is { Length: > 0 } commentHref",
            cardPage,
            StringComparison.Ordinal);
        Assert.Contains("ProjectRoutes.Card(project.Handle, cardId)", cardPage, StringComparison.Ordinal);

        // The caption is a key both languages carry - an English caption on a Russian screen is the failure
        // this pair of assertions exists to catch.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            Assert.Contains("name=\"CommentOriginTag\"", resx, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_related_card_shows_its_current_status_the_way_the_board_draws_one()
    {
        var root = FindRepositoryRoot();
        var cardPage = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The related-cards row asks for the other card's state and draws it with the one badge the rest of
        // the product uses for a status - asking is not optional, and neither is the shared view.
        Assert.Contains("RelatedStageState(link)", cardPage, StringComparison.Ordinal);
        Assert.Contains("aiko-tag @StageStateView.TagClass(relatedState)", cardPage, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(StageStateView.LabelKey(relatedState))", cardPage, StringComparison.Ordinal);

        // A card the snapshot does not hold is left without a badge: "nothing known" is not "pending".
        Assert.Contains("related is null", cardPage, StringComparison.Ordinal);

        // The state is derived in one place. Both screens go through it, and the board no longer filters the
        // runs itself - that second copy is what let the two screens drift apart.
        Assert.Contains(
            "StageStateView.Of(Board.StageRuns, related.Reference.CardId, related.StageId)",
            cardPage,
            StringComparison.Ordinal);
        var board = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardSection.razor"));
        Assert.Contains(
            "StageStateView.Of(Board.StageRuns, card.Reference.CardId, card.StageId)",
            board,
            StringComparison.Ordinal);
        Assert.DoesNotContain("run.CardId", board, StringComparison.Ordinal);

        var stateView = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Services", "StageStateView.cs"));
        Assert.Contains(
            "public static StageState Of(IReadOnlyList<StageRunSummary>? runs, string cardId, string stageId)",
            stateView,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_file_tabs_end_with_the_files_that_fell_outside_the_declared_scope()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The third tab is the deviation, not a union of everything: it is the list a reader checks a card by,
        // and the same one the footer's DoD line counts.
        Assert.Contains("Loc.Get(\"OutOfScope\")", text, StringComparison.Ordinal);
        Assert.Contains("Files=\"BoardSection.FindOutOfScopeFiles(Card)\"", text, StringComparison.Ordinal);
        Assert.Contains("Warning=\"true\"", text, StringComparison.Ordinal);

        // The union and its caption are gone: a tab that says "all scope" while the deviation is what matters
        // is the lie this replaced.
        Assert.DoesNotContain("AllScope", text, StringComparison.Ordinal);
        Assert.DoesNotContain("private IReadOnlyList<string> ScopeFiles", text, StringComparison.Ordinal);

        // The caption lives in both languages, and the old key has left both.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            Assert.Contains("name=\"OutOfScope\"", resx, StringComparison.Ordinal);
            Assert.DoesNotContain("name=\"AllScope\"", resx, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_board_lists_the_runs_the_project_is_working_on()
    {
        var root = FindRepositoryRoot();
        var board = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));

        // The panel reads the project's own stage runs to learn which pairs are unfinished, and asks a card for
        // its details only when that card is one of them - walking every card is what the requirement forbids.
        Assert.Contains("board.StageRuns", board, StringComparison.Ordinal);
        Assert.Contains("ActiveRunStates", board, StringComparison.Ordinal);
        Assert.Contains("/cards/{Uri.EscapeDataString(cardId)}/executions", board, StringComparison.Ordinal);

        // A row opens the card through the canonical address, so the link stays shareable.
        Assert.Contains("OpenCard(row.CardId)", board, StringComparison.Ordinal);

        // The captions live in both languages.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[] { "ActiveRunsTitle", "ActiveRunsNone", "ActiveRunsNoAgent" })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_card_page_steers_a_run_through_the_execution_endpoints()
    {
        var root = FindRepositoryRoot();
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // Every life-cycle action the daemon offers has a control on the runs tab, and all of them are built
        // from one address helper: six hand-written URLs would let one of them drift from the daemon's routes.
        Assert.Contains("ExecutionAction(run.Id, action)", inspector, StringComparison.Ordinal);
        foreach (var action in new[]
                 {
                     "pause", "resume", "handoff", "complete", "cancel", "scope-response", "commit-approval"
                 })
        {
            Assert.Contains($"\"{action}\"", inspector, StringComparison.Ordinal);
        }

        // Starting a stage addresses the card's own executions - the same collection the agent's tool creates -
        // and the panel names the run it acts on, so a click cannot hit the wrong one silently.
        Assert.Contains(
            "/cards/{Uri.EscapeDataString(Card.Reference.CardId)}/executions",
            inspector,
            StringComparison.Ordinal);
        Assert.Contains("StartStageRequest(Card.StageId", inspector, StringComparison.Ordinal);

        // The captions live in both languages, and the failure text goes through the shared reader.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "ExecutionActions", "StartStage", "PauseRun", "ResumeRun", "CancelRun", "CompleteRun",
                         "HandoffRun", "ApproveScope", "RefuseScope", "ApproveCommit", "RejectCommit",
                         "ExecutionActionFailed"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_card_starts_a_configured_instance_and_shows_its_live_log()
    {
        var root = FindRepositoryRoot();
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));
        var state = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Services", "WorkspaceState.cs"));

        // Starting names a configured instance, not only an adapter: the instance is what carries the
        // environment that turns one Claude Code into Claude, Claude DeepSeek or Claude local.
        Assert.Contains("LaunchInstances", inspector, StringComparison.Ordinal);
        Assert.Contains(
            "StartStageRequest(Card.StageId, SelectedAdapterId, _stageInstance)",
            inspector,
            StringComparison.Ordinal);
        Assert.Contains("LaunchRunAsync", inspector, StringComparison.Ordinal);
        Assert.Contains("\"launch\"", inspector, StringComparison.Ordinal);

        // The log arrives live from the project stream and is paged from the execution's own endpoint.
        Assert.Contains("ExecutionLogReceived", state, StringComparison.Ordinal);
        Assert.Contains("ExecutionLog", state, StringComparison.Ordinal);
        Assert.Contains("aikoScrollToBottom", inspector, StringComparison.Ordinal);
        Assert.Contains("/log?after=", inspector, StringComparison.Ordinal);
        Assert.Contains("AttemptStarted", inspector, StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "LaunchInstance", "LaunchAgent", "LiveLog", "LogFollow", "LogEmpty",
                         "AttemptStarted", "AttemptFinished", "AttemptExitReason"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_log_scroll_helper_is_defined_outside_the_pairing_handler()
    {
        var script = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "wwwroot", "js", "aiko-events.js"));

        // The live log calls this helper on every page load. It used to be defined inside the pairing
        // handler, so every page without a pairing code never created it - and the Runs tab answered with
        // "aikoScrollToBottom is not a function".
        var pair = script.IndexOf("window.aikoPair = function", StringComparison.Ordinal);
        Assert.True(pair >= 0, "The pairing handler should stay in the script.");
        var bodyStart = script.IndexOf('{', pair);
        var depth = 0;
        var bodyEnd = -1;
        for (var index = bodyStart; index < script.Length; index++)
        {
            if (script[index] == '{')
            {
                depth++;
            }
            else if (script[index] == '}' && --depth == 0)
            {
                bodyEnd = index;
                break;
            }
        }

        Assert.True(bodyEnd > bodyStart, "The pairing handler should close.");
        var body = script[bodyStart..(bodyEnd + 1)];
        Assert.DoesNotContain("aikoScrollToBottom", body, StringComparison.Ordinal);
        Assert.DoesNotContain("aikoScrollIntoView", body, StringComparison.Ordinal);
        Assert.Contains("window.aikoScrollToBottom = function", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Launch_mode_is_edited_at_the_project_stage_and_installation_levels()
    {
        var root = FindRepositoryRoot();
        var settings = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "SettingsEditor.razor"));
        var workflow = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "WorkflowInspector.razor"));
        var launchMode = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AgentLaunchModePanel.razor"));
        var agentsPage = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AgentsPage.razor"));
        var daemon = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "DaemonPage.razor"));
        var agentInstances = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AgentInstances.razor"));

        Assert.Contains("_launchMode", settings, StringComparison.Ordinal);
        Assert.Contains("new LaunchSettings(launchMode)", settings, StringComparison.Ordinal);
        Assert.Contains("OnWorkspaceModeChanged", settings, StringComparison.Ordinal);
        Assert.Contains("value=\"Worktree\"", settings, StringComparison.Ordinal);
        Assert.Contains("stage.AgentLaunchMode", workflow, StringComparison.Ordinal);
        Assert.Contains("ParseLaunchMode", workflow, StringComparison.Ordinal);
        Assert.Contains("api/v1/settings/user", launchMode, StringComparison.Ordinal);
        Assert.Contains("SaveUserLaunchModeAsync", launchMode, StringComparison.Ordinal);
        Assert.Contains("<AgentLaunchModePanel", agentsPage, StringComparison.Ordinal);
        Assert.Contains("<AgentBridges", daemon, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveUserLaunchModeAsync", daemon, StringComparison.Ordinal);
        Assert.Contains("AgentEnabled", agentInstances, StringComparison.Ordinal);
        Assert.Contains("AgentPriority", agentInstances, StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "LaunchMode", "LaunchModeHint", "LaunchModeInherit", "LaunchModeManual",
                         "LaunchModeManualConfirm", "LaunchModeAutomatic", "SaveLaunchMode",
                         "AgentEnabled", "AgentPriority", "WorkspaceModeHint", "WorktreeOption"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_settings_screen_offers_the_scope_expansion_policy()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "SettingsEditor.razor"));

        // The three answers the other action policies offer, on a policy of their own, and the screen reaches
        // the same policy the daemon enforces rather than keeping a second copy of it.
        Assert.Contains("ScopeExpansionOptions", page, StringComparison.Ordinal);
        Assert.Contains(
            "Choice(\"scope-expansion\", option, _scopeExpansionPolicy",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "_scopeExpansionPolicy = execution.ScopeExpansionPolicy;",
            page,
            StringComparison.Ordinal);

        // Both languages carry the captions, or the screen would read as English on a Russian page.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "ScopeExpansionPolicy",
                         "ScopeExpansionPolicyHint",
                         "ScopeExpansionDenyTitle",
                         "ScopeExpansionDenyHint",
                         "ScopeExpansionAskTitle",
                         "ScopeExpansionAskHint",
                         "ScopeExpansionAllowTitle",
                         "ScopeExpansionAllowHint"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_daemon_screen_surfaces_the_drift_the_doctor_finds_and_not_a_second_check()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AgentBridges.razor"));

        // An agent configuration that points at an old port is the doctor's finding, and this screen shows
        // the doctor's own list: it asks the diagnostics endpoint and filters by the shared area constant
        // instead of deciding staleness here, where the two rules would drift apart.
        Assert.Contains("api/v1/system/diagnostics", page, StringComparison.Ordinal);
        Assert.Contains("DiagnosticFinding.AgentConfigArea", page, StringComparison.Ordinal);
        Assert.Contains("AgentConfigDrift", page, StringComparison.Ordinal);

        // The other failure the same inspection reports: the entry is present and current, so the agent reads
        // as connected, while the credential it names cannot be used. Its own area, so the drift wording
        // above cannot be printed about it.
        Assert.Contains("DiagnosticFinding.AgentCredentialArea", page, StringComparison.Ordinal);
        Assert.Contains("AgentCredentialProblem", page, StringComparison.Ordinal);

        // Both texts each block uses exist in both languages.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "AgentConfigDrift",
                         "AgentConfigDriftHint",
                         "AgentCredentialProblem",
                         "AgentCredentialProblemHint"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_linked_projects_registry_has_a_rail_item_and_a_screen_of_its_own()
    {
        var root = FindRepositoryRoot();
        var rail = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "LinkedProjectsPage.razor"));
        var settings = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "ProjectSettingsPage.razor"));

        // The rail leads to the registry, in the project's own group and addressed by its readable handle -
        // the same shape every other project screen uses.
        Assert.Contains("SectionHref(open.Handle, \"links\")", rail, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"LinkedProjectsNav\")", rail, StringComparison.Ordinal);

        // The screen owns the route and the whole registry: the list, adding a link ...
        Assert.Contains("@page \"/p/{ProjectId}/links\"", page, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"LinkedProjectsNone\")", page, StringComparison.Ordinal);
        Assert.Contains("AddLinkAsync", page, StringComparison.Ordinal);
        Assert.Contains("RemoveLinkAsync(item)", page, StringComparison.Ordinal);

        // ... and correcting a description, which is the half the settings panel never had: a row opens for
        // editing, saves with its own button and can be abandoned.
        Assert.Contains("BeginEdit(item)", page, StringComparison.Ordinal);
        Assert.Contains("SaveLinkAsync(item)", page, StringComparison.Ordinal);
        Assert.Contains("CancelEdit", page, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"LinkedProjectsEdit\")", page, StringComparison.Ordinal);

        // A link is more than its sentence: where the neighbour's reference lives, and when work does and does
        // not belong there, are edited on the same screen - in the form that adds a link and in the row that
        // corrects one - because a reference an agent cannot read is a reference nobody wrote down.
        Assert.Contains("LinkedProjectsReference", page, StringComparison.Ordinal);
        Assert.Contains("LinkedProjectsWhenToUse", page, StringComparison.Ordinal);
        Assert.Contains("LinkedProjectsWhenNotToUse", page, StringComparison.Ordinal);
        Assert.Contains("Value=\"@_linkReference\"", page, StringComparison.Ordinal);
        Assert.Contains("Value=\"@_editingReference\"", page, StringComparison.Ordinal);
        Assert.Contains("new LinkProjectRequest(description, reference, whenToUse, whenNotToUse)", page, StringComparison.Ordinal);

        // A row shows only what the entry carries, so a link written before these texts existed reads exactly
        // as it did - its description and nothing else.
        Assert.Contains("private static IReadOnlyList<string> Notes(ProjectLink link)", page, StringComparison.Ordinal);
        Assert.Contains("if (!string.IsNullOrWhiteSpace(value))", page, StringComparison.Ordinal);

        // The project is excluded by either of its names, because the route carries the handle while the
        // registry stores the id: matching only one of them would offer the project itself for linking.
        Assert.Contains("StringComparer.Ordinal.Equals(project.Handle, ProjectId)", page, StringComparison.Ordinal);
        Assert.Contains("StringComparer.Ordinal.Equals(project.Id, ProjectId)", page, StringComparison.Ordinal);

        // The settings page points at the screen instead of carrying a second editor of the same file, and
        // the pointer is built from the handle rather than from the id.
        Assert.Contains("LinksHref(board.Project.Handle)", settings, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"LinkedProjectsOpen\")", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("LinkedProjectsAdd", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("AddLinkAsync", settings, StringComparison.Ordinal);

        // Every caption the rail and the screen use exists in both languages.
        string[] keys =
        [
            "LinkedProjectsNav",
            "LinkedProjectsMovedHint",
            "LinkedProjectsOpen",
            "LinkedProjectsEdit",
            "LinkedProjectsSave",
            "LinkedProjectsCancel",
            "LinkedProjectsReference",
            "LinkedProjectsReferencePlaceholder",
            "LinkedProjectsWhenToUse",
            "LinkedProjectsWhenToUsePlaceholder",
            "LinkedProjectsWhenNotToUse",
            "LinkedProjectsWhenNotToUsePlaceholder"
        ];
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in keys)
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_appearance_screen_lists_the_languages_from_code_and_none_of_them_by_hand()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AppearancePage.razor"));

        // The screen owns the route and offers the choice from the one list in code. The names come from
        // ICU, so no language needs a resource key of its own either.
        Assert.Contains("@page \"/appearance\"", page, StringComparison.Ordinal);
        Assert.Contains("Items=\"@UiLanguages.Supported\"", page, StringComparison.Ordinal);
        Assert.Contains("ItemLabel=\"@UiLanguages.DisplayName\"", page, StringComparison.Ordinal);

        // A language spelled out in the markup would be a second copy of the list, and the copy nobody
        // updates: adding Loc.<culture>.resx has to stay enough.
        Assert.DoesNotContain("\"en\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ru\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<option", page, StringComparison.Ordinal);

        // The choice is stored under the key the .NET side reads, and only then does the page reload -
        // the decision STORY-14's analysis records, and the order that makes it work.
        Assert.Contains("localStorage.setItem", page, StringComparison.Ordinal);
        Assert.Contains("UiLanguages.PreferenceKey", page, StringComparison.Ordinal);
        Assert.Contains("forceLoad: true", page, StringComparison.Ordinal);

        // The rail leads to it, in the installation's own group.
        var rail = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));
        Assert.Contains("Href=\"/appearance\"", rail, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"AppearanceNav\")", rail, StringComparison.Ordinal);

        // Every caption the rail and the screen use exists in both languages.
        string[] keys =
        [
            "AppearanceNav",
            "AppearanceTitle",
            "AppearanceHint",
            "AppearanceLanguage",
            "AppearanceLanguageHint",
            "AppearanceReloadHint"
        ];
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in keys)
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_appearance_screen_offers_the_three_modes_the_theme_service_knows()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AppearancePage.razor"));

        // One control with one value out of three. FlareColorModeToggle is a boolean and cannot express
        // "auto", and an "auto" option beside it would be a second control on the same axis - the two
        // could then contradict each other, and the person would not know what they had changed. The
        // value type is nullable because Flare's single-select group refuses a type that cannot say
        // "nothing is selected"; Mandatory only stops the user from clearing a real choice (TASK-383).
        Assert.Contains("FlareToggleGroup TValue=\"ThemeMode?\"", page, StringComparison.Ordinal);
        Assert.Contains("Value=\"@((ThemeMode?)ThemeService.Mode)\"", page, StringComparison.Ordinal);
        Assert.Contains("SetModeAsync(ThemeMode? mode)", page, StringComparison.Ordinal);
        Assert.Contains("Mandatory=\"true\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<FlareColorModeToggle", page, StringComparison.Ordinal);

        // The states are the enum's values rather than strings, and the choice goes to the service: the
        // provider is what remembers it, not this screen.
        Assert.Contains("Value=\"@ThemeMode.Auto\"", page, StringComparison.Ordinal);
        Assert.Contains("Value=\"@ThemeMode.Light\"", page, StringComparison.Ordinal);
        Assert.Contains("Value=\"@ThemeMode.Dark\"", page, StringComparison.Ordinal);
        Assert.Contains("ValueChanged=\"SetModeAsync\"", page, StringComparison.Ordinal);
        Assert.Contains("ThemeService.SetModeAsync(", page, StringComparison.Ordinal);

        // Not offered while the palette carries two schemes and nothing would answer the fourth state.
        Assert.DoesNotContain("HighContrast", page, StringComparison.Ordinal);

        // Every caption exists in both languages.
        string[] keys =
        [
            "AppearanceMode",
            "AppearanceModeHint",
            "AppearanceModeAuto",
            "AppearanceModeLight",
            "AppearanceModeDark"
        ];
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in keys)
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_appearance_screen_offers_every_palette_the_theme_ships()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "AppearancePage.razor"));

        // The list is the theme's, not a constant and not markup: IThemeService.Palettes is what a theme
        // ships, so a fourth palette is added in the theme and appears on this screen untouched.
        Assert.Contains("Items=\"@PaletteIds\"", page, StringComparison.Ordinal);
        Assert.Contains("ThemeService.Palettes", page, StringComparison.Ordinal);

        // A palette names itself - the row reads the Palette's own Name and Source - so no palette name is
        // written out here and none needs a resource key that would then need translating.
        Assert.Contains("palette.Name", page, StringComparison.Ordinal);
        Assert.Contains("palette.Source", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Kinetic Orchestration", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Cyber Amber", page, StringComparison.Ordinal);

        // The value is the id: it is what SetPaletteAsync takes and what the provider stores, while the
        // label is what the reader sees. Strongly-typed args, not a hand-written list of options.
        Assert.Contains("ItemLabel=\"@PaletteLabel\"", page, StringComparison.Ordinal);
        Assert.Contains("ThemeService.CurrentPalette.Id", page, StringComparison.Ordinal);
        Assert.Contains("ThemeService.SetPaletteAsync(", page, StringComparison.Ordinal);

        // FlareColorCustomizer repaints one role - the "paint the roles yourself" axis, which is outside
        // this story - so it is not this screen's control.
        Assert.DoesNotContain("<FlareColorCustomizer", page, StringComparison.Ordinal);

        // Every caption the axis uses exists in both languages.
        string[] keys =
        [
            "AppearancePalette",
            "AppearancePaletteHint"
        ];
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in keys)
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_command_block_is_a_panel_of_its_own_between_the_state_and_the_triage()
    {
        var text = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        var state = text.IndexOf("@Loc.Get(\"ExecutionState\")", StringComparison.Ordinal);
        var command = text.IndexOf("@Loc.Get(\"CommandsTitle\")", StringComparison.Ordinal);
        var triage = text.IndexOf("@Loc.Get(\"TriageScore\")", StringComparison.Ordinal);

        // The order on the page is the order in the markup: the state, then the command, then the triage the
        // command used to be drawn inside of.
        Assert.True(
            state >= 0 && command > state && triage > command,
            "The command block should stand between the execution state and the triage panel.");

        // Its own container rather than the triage's: the nearest panel opening above the command title has
        // no trace of the triage header after it, so the two headings belong to different panels.
        var panel = text.LastIndexOf("<FlarePaper", command, StringComparison.Ordinal);
        Assert.True(panel >= 0, "The command block should sit inside a panel.");
        Assert.DoesNotContain("TriageScore", text[panel..command], StringComparison.Ordinal);

        // And that panel closes before the save button: saving the card is not part of placing a command.
        var closes = text.IndexOf("</FlarePaper>", command, StringComparison.Ordinal);
        var save = text.IndexOf("<FlareButton FullWidth=\"true\"", command, StringComparison.Ordinal);
        Assert.True(
            closes > 0 && save > closes,
            "The save button belongs to the triage panel, not to the command block.");
    }

    [Fact]
    public void The_card_banner_reports_the_effective_priority_the_way_the_panel_does()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardPage.razor"));
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The fifth counter: the label the dictionary already carries, and the figure the formula produces.
        Assert.Contains(
            "(Loc.Get(\"EstimateTitle\"), DisplayFormat.Priority(effective), false)",
            page,
            StringComparison.Ordinal);

        // The same entry, the same helper and the same formatter as the card's own panel - one page
        // stating one figure in two ways is what adding the counter was meant to avoid.
        Assert.Contains("CardPriorityView.Effective(", page, StringComparison.Ordinal);
        Assert.Contains("CardPriorityView.Effective(", inspector, StringComparison.Ordinal);
        Assert.Contains("DisplayFormat.Priority(", inspector, StringComparison.Ordinal);
    }


    [Fact]
    public void The_card_number_is_a_copy_control_that_copies_the_id_without_the_hash()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardPage.razor"));

        // Pressing the header's number copies the id a command names the card by - without the "#", which
        // is only how the screen writes it - through the one control in this product that copies ...
        Assert.Contains("<FlareClipboard Text=\"@Card.Reference.CardId\"", page, StringComparison.Ordinal);
        Assert.Contains("Variant=\"ButtonVariant.Text\"", page, StringComparison.Ordinal);

        // ... while the screen keeps writing the number with its hash, and the press says what it did.
        Assert.Contains("@($\"#{Card.Reference.CardId}\")", page, StringComparison.Ordinal);
        Assert.Contains("<FeedbackContent>", page, StringComparison.Ordinal);

        // A second way of copying is what this replaced, so there is none: the client never reaches for
        // the browser's own clipboard API.
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "src", "Aiko.Pwa"), "*.razor", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(
                         Path.Combine(root, "src", "Aiko.Pwa"), "*.cs", SearchOption.AllDirectories)))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.DoesNotContain("navigator.clipboard", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_command_block_offers_the_two_run_commands_with_this_card_number()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // Both examples carry this card's own number, built the way the estimate's command is built ...
        Assert.Contains("$\"/aiko-run {Card.Reference.CardId}\"", text, StringComparison.Ordinal);
        Assert.Contains("$\"/aiko-run {Card.Reference.CardId} --all\"", text, StringComparison.Ordinal);
        Assert.Contains("private IReadOnlyList<string> RunCommands =>", text, StringComparison.Ordinal);

        // ... and they are drawn through the copy control, so pressing one takes the command with it.
        Assert.Contains("FlareClipboard Text=\"@example\"", text, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"CommandExamples\")", text, StringComparison.Ordinal);

        // The block this belongs to is the one that places a request, so the examples stand inside it and
        // before the panel closes.
        var command = text.IndexOf("Loc.Get(\"CommandsTitle\")", StringComparison.Ordinal);
        var examples = text.IndexOf("RunCommands", StringComparison.Ordinal);
        var closes = text.IndexOf("</FlarePaper>", command, StringComparison.Ordinal);
        Assert.True(
            command >= 0 && examples > command && closes > examples,
            "The run examples should stand inside the command block.");
    }

    [Fact]
    public void A_related_card_states_the_stage_it_stands_in()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // The row asks for the related card's stage and draws it as a tag ...
        Assert.Contains("RelatedStageCaption(link)", text, StringComparison.Ordinal);
        Assert.Contains("private string? RelatedStageCaption(CardRelation relation)", text, StringComparison.Ordinal);
        Assert.Contains("<span class=\"aiko-tag aiko-tag--quiet\">@relatedStage</span>", text, StringComparison.Ordinal);

        // ... named from the card's own workflow, which is what the card's header reads as well - a stage
        // the workflow no longer holds falls back to its id rather than to a translated constant.
        Assert.Contains(
            "?.Stages.FirstOrDefault(stage => StringComparer.Ordinal.Equals(stage.Id, related.StageId))",
            text,
            StringComparison.Ordinal);
        Assert.Contains("?.Title ?? related.StageId;", text, StringComparison.Ordinal);

        // A relation to a card the snapshot does not hold says nothing - neither a stage nor a state.
        Assert.Contains("if (RelatedCard(relation) is not { } related)", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The number is the one thing that opens a card, and it opens it as a real link.
    /// </summary>
    /// <remarks>
    /// Restored after the markup moved: the number used to be a <c>FlareNavLink</c>, which carries a button's
    /// height, and is now a <c>FlareLink</c> - an anchor at the surrounding line height. The rule the fact
    /// states did not change with the component, so it is written against the markup as it stands: a real
    /// link, built by the one helper that speaks routes, and by nothing else.
    /// </remarks>
    /// <summary>
    /// The card page opens with Flare's own breadcrumb, and every step but the current one is a link.
    /// </summary>
    /// <remarks>
    /// The row used to be hand-built and only its middle step worked, so the steps a reader could see were
    /// mostly dead. The trail is Flare's now: the project's screen, the board, and the projection - which is a
    /// section of the board, so that step leads there too - with the card drawn as the current step.
    /// </remarks>
    [Fact]
    public void The_card_page_opens_with_a_real_breadcrumb()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardPage.razor"));

        Assert.Contains("<FlareBreadcrumb Items=\"@CrumbItems\"", page, StringComparison.Ordinal);
        Assert.Contains("new(State.Board?.Project.Name ?? ProjectId, ProjectRoutes.Overview(ProjectId))", page, StringComparison.Ordinal);
        Assert.Contains("new(Loc.Get(\"KanbanBoard\"), BoardHref)", page, StringComparison.Ordinal);
        Assert.Contains("new(ProjectionCaption, BoardHref)", page, StringComparison.Ordinal);

        // The hand-built trail is gone, and its stylesheet with it: no dead rule is left behind.
        Assert.DoesNotContain("aiko-crumb", page, StringComparison.Ordinal);
        var css = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "wwwroot", "css", "app.css"));
        Assert.DoesNotContain(".aiko-crumb", css, StringComparison.Ordinal);
    }

    [Fact]
    public void The_board_opens_a_card_by_its_number_and_by_nothing_else()
    {
        var root = FindRepositoryRoot();
        var board = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardSection.razor"));

        // The whole card is not a handler: no wrapper opens it, and nothing here raises a selection.
        Assert.DoesNotContain("aiko-card__open", board, StringComparison.Ordinal);
        Assert.DoesNotContain("OnCardSelected", board, StringComparison.Ordinal);

        // The number is a real link, built by the one helper that speaks routes, and by the project's
        // readable handle - the shape that makes the middle button and Ctrl+click work.
        Assert.Contains("<FlareLink Href=\"@CardHref(card)\" Class=\"aiko-card__id\">", board, StringComparison.Ordinal);
        Assert.Contains("ProjectRoutes.Card(Board.Project.Handle, card.Reference.CardId)", board, StringComparison.Ordinal);

        // The board page keeps no way of opening a card of its own; the link is the only one left.
        var view = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));
        Assert.DoesNotContain("OnCardSelected", view, StringComparison.Ordinal);

        // And the stylesheet says the same: the number looks like a link, the card keeps the plain cursor.
        var css = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "wwwroot", "css", "app.css"));
        Assert.Contains(".aiko-card__id {", css, StringComparison.Ordinal);
        Assert.DoesNotContain(".aiko-card__open", css, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_example_caption_is_in_both_languages()
    {
        var root = FindRepositoryRoot();
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            Assert.Contains("name=\"CommandExamples\"", resx, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_cross_project_settings_state_which_direction_each_one_is()
    {
        var root = FindRepositoryRoot();
        var editor = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "SettingsEditor.razor"));

        // Two settings of opposite direction used to share one heading, and only a hint said which was which - so
        // a person a *sending* project had refused read the *receiving* project's screen, found it correct, and
        // looked no further. Each direction now names itself ...
        Assert.Contains("Loc.Get(\"CrossProjectWrite\")", editor, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"CrossProjectTargets\")", editor, StringComparison.Ordinal);

        // ... the list of projects this one may write to says what an empty list means, which the old block left
        // to a placeholder to imply ...
        Assert.Contains("Loc.Get(\"CrossProjectTargetsHint\")", editor, StringComparison.Ordinal);

        // ... and the title that stood over both of them is gone rather than repeated above the pair.
        Assert.DoesNotContain("Loc.Get(\"CrossProjectPolicy\")", editor, StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            Assert.Contains("name=\"CrossProjectWrite\"", resx, StringComparison.Ordinal);
            Assert.Contains("name=\"CrossProjectPolicyHint\"", resx, StringComparison.Ordinal);
            Assert.Contains("name=\"CrossProjectTargets\"", resx, StringComparison.Ordinal);
            Assert.Contains("name=\"CrossProjectTargetsHint\"", resx, StringComparison.Ordinal);
            Assert.DoesNotContain("name=\"CrossProjectPolicy\"", resx, StringComparison.Ordinal);
        }

        // The hint that said the opposite is gone from both languages. It claimed the setting stated what another
        // project may do *here*, while the daemon reads this project's own policy when it writes elsewhere and
        // never consults the receiving project's settings - which is how a person refused by a neighbour's list
        // ended up reading this screen and finding it correct.
        var english = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Resources", "Loc.resx"));
        var russian = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Resources", "Loc.ru.resx"));
        Assert.DoesNotContain("may do to this one", english, StringComparison.Ordinal);
        Assert.DoesNotContain("Что другой проект может сделать с этим", russian, StringComparison.Ordinal);
        Assert.Contains("working here", english, StringComparison.Ordinal);
        Assert.Contains("работающий здесь", russian, StringComparison.Ordinal);
    }

    [Fact]
    public void The_rail_names_the_library_with_a_link_to_its_repository_and_the_version_the_client_loaded()
    {
        var root = FindRepositoryRoot();
        var layout = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));

        // The name opens the library's repository: a plain anchor in a new tab. FlareNavLink is the app's
        // own route control - it marks the active route, and an address outside the app has none to mark.
        // The layout holds other anchors now - the skip link into the content comes first, because that is
        // where a keyboard should reach - so the repository's link is found by what it says rather than by
        // being the only anchor in the file.
        var link = Regex.Matches(
                layout,
                @"<a(?<attributes>[^>]*)>(?<content>.*?)</a>",
                RegexOptions.Singleline)
            .FirstOrDefault(match => match.Groups["content"].Value.Contains("Flare.Blazor", StringComparison.Ordinal));
        Assert.NotNull(link);
        Assert.True(link.Success, "The library's name should be drawn as an anchor.");
        Assert.Contains("Flare.Blazor", link.Groups["content"].Value, StringComparison.Ordinal);
        Assert.Contains("target=\"_blank\"", link.Groups["attributes"].Value, StringComparison.Ordinal);
        Assert.Contains("rel=\"noreferrer\"", link.Groups["attributes"].Value, StringComparison.Ordinal);

        // The address is the one the READMEs name, reached through a constant rather than typed out twice:
        // a dependency's address is a fact about the dependency, not interface text a translator rewrites.
        var href = Regex.Match(
            link.Groups["attributes"].Value,
            @"href=""@(?<name>[A-Za-z_][A-Za-z0-9_]*)""");
        Assert.True(href.Success, "The link's address should come from a constant.");
        var declared = Regex.Match(
            layout,
            @"private const string " + href.Groups["name"].Value + @" = ""(?<url>https?://[^""]+)"";");
        Assert.True(declared.Success, "The address should stay a declared constant.");
        foreach (var readme in new[] { "README.md", "README.ru.md" })
        {
            var documented = Regex.Match(
                File.ReadAllText(Path.Combine(root, readme)),
                @"\[Flare\.Blazor\]\((?<url>[^)]+)\)");
            Assert.True(documented.Success, $"{readme} should name the library's repository.");
            Assert.Equal(declared.Groups["url"].Value, documented.Groups["url"].Value);
        }

        // The version comes from the package's informational version, and the caption is what the rail
        // prints. The assembly identity is where it used to be read - the Flare packages carry 0.0.0.0
        // there, which is how "v0.0.0" reached the screen.
        Assert.DoesNotContain("GetName().Version", layout, StringComparison.Ordinal);
        Assert.Contains("AssemblyInformationalVersionAttribute", layout, StringComparison.Ordinal);
        Assert.Contains("@FlareVersionCaption", layout, StringComparison.Ordinal);

        // And the caption follows the package Aiko.Pwa.csproj actually references, so a number written
        // into the code (or into this test) cannot outlive the package it describes.
        var package = Regex.Match(
            File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Aiko.Pwa.csproj")),
            @"<PackageReference[^>]*Include=""Flare\.Blazor""[^>]*>");
        Assert.True(package.Success, "Aiko.Pwa.csproj should reference the Flare.Blazor package.");
        var referenced = Regex.Match(package.Value, @"Version=""(?<version>[^""]+)""");
        Assert.True(referenced.Success, "The Flare.Blazor reference should state the version it pins.");
        var assembly = typeof(FlareText).Assembly;
#if AIKO_LOCAL_FLARE
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Assert.NotNull(informational);
        var expectedVersion = informational.InformationalVersion.Split('+')[0];
#else
        var expectedVersion = referenced.Groups["version"].Value;
#endif
        Assert.Equal("v" + expectedVersion, MainLayout.FlareVersionCaption);
        Assert.Equal(expectedVersion, MainLayout.VersionOf(assembly));

        // A version of nothing but zeros counts as unstated, so the caption's old text is gone from the
        // client for good rather than merely overwritten in the one place that printed it.
        var offenders = new List<string>();
        foreach (var extension in new[] { "*.cs", "*.razor" })
        {
            foreach (var file in Directory.EnumerateFiles(
                         Path.Combine(root, "src", "Aiko.Pwa"), extension, SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                if (File.ReadAllText(file).Contains("v0.0.0", StringComparison.Ordinal))
                {
                    offenders.Add(file);
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "A zero is what an assembly says when it says nothing, and it should read as a dash:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void The_backlog_slice_counts_what_the_rail_counts_and_follows_a_filtered_set()
    {
        var cards = new[]
        {
            CardIn("TASK-1", "Task", WorkflowDefinition.BacklogStageId),
            CardIn("TASK-2", "Task", "implementation"),
            CardIn("STORY-1", "Story", WorkflowDefinition.BacklogStageId)
        };

        // With no type filter the board shows every card, so the slice reports what the rail's backlog tag
        // reports ...
        Assert.Equal(2, BoardMetrics.BacklogCount(cards));

        // ... and with a type picked it reports the backlog of the cards the tile above it counts.
        var tasks = cards
            .Where(card => StringComparer.OrdinalIgnoreCase.Equals(card.Kind, "Task"))
            .ToArray();
        Assert.Equal(1, BoardMetrics.BacklogCount(tasks));

        // Both numbers are the one rule, so the rail's project-wide count is the sum of the slices over any
        // partition of the cards - which is what keeps two numbers for one thing from drifting apart.
        Assert.Equal(
            BoardMetrics.BacklogCount(cards),
            BoardMetrics.BacklogCount(tasks) +
            BoardMetrics.BacklogCount(cards.Where(card => !StringComparer.OrdinalIgnoreCase.Equals(card.Kind, "Task"))));
    }

    [Fact]
    public void The_board_carries_the_archive_beside_the_work_and_can_bring_a_card_back()
    {
        var root = FindRepositoryRoot();
        var view = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));

        // The view is a third group of switches, and it stands after the two that describe work.
        var types = view.IndexOf("AdditionalAttributes=\"@TypeFilterAttributes\"", StringComparison.Ordinal);
        var waiting = view.IndexOf("AdditionalAttributes=\"@WaitingFilterAttributes\"", StringComparison.Ordinal);
        var mode = view.IndexOf("AdditionalAttributes=\"@ModeFilterAttributes\"", StringComparison.Ordinal);
        Assert.True(types > 0 && waiting > types, "Types, then the answer filter.");
        Assert.True(mode > waiting, "The view group stands last: types, answer, view.");

        // Switching to the archive steps aside everything that counts work, answer filter included ...
        Assert.Contains("@if (!ArchiveOnly)", view, StringComparison.Ordinal);
        Assert.Contains("private bool ArchiveOnly { get; set; }", view, StringComparison.Ordinal);
        Assert.Contains("private Task SelectArchiveAsync(bool archiveOnly)", view, StringComparison.Ordinal);
        Assert.Contains("WaitingOnly = false;", view, StringComparison.Ordinal);

        // ... and the archive is drawn from the snapshot's own second collection, narrowed by the type filter
        // rather than asked for again.
        Assert.Contains("@if (ArchiveOnly)", view, StringComparison.Ordinal);
        Assert.Contains("State.Board?.ArchivedCards ?? []", view, StringComparison.Ordinal);
        Assert.Contains("_pickedKinds.Contains(card.Kind)", view, StringComparison.Ordinal);
        Assert.Contains("RestoreCardAsync(row)", view, StringComparison.Ordinal);

        // The card's own action asks the domain whether the card is finished instead of restating the rule, and
        // says why when it is not offered: a button drawn where the daemon would refuse is the one failure this
        // screen must not have.
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));
        Assert.Contains(
            "CardCompletion.IsFinished(workflow, Card.StageId, stageRun?.StateValue)",
            inspector,
            StringComparison.Ordinal);
        Assert.Contains("@if (Card.IsArchived)", inspector, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"ArchiveNotFinished\")", inspector, StringComparison.Ordinal);
        Assert.Contains("new ArchiveCardRequest(archived, Card.Revision)", inspector, StringComparison.Ordinal);

        // Every key the two screens ask for exists in both dictionaries - the localization contract, checked
        // here as well because a key added to one file alone is invisible until a person reads the screen.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "BoardModeFilter", "BoardModeBoard", "BoardModeArchive", "ArchiveTitle", "ArchiveHint",
                         "ArchiveEmpty", "ArchiveRestore", "ArchiveWhen", "ArchiveWhenUnknown", "ArchiveFailed",
                         "ArchiveCard", "ArchiveCardHint", "RestoreCard", "RestoreCardHint", "ArchiveNotFinished"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_board_offers_sending_the_finished_cards_to_the_archive()
    {
        var root = FindRepositoryRoot();
        var view = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));

        // The action stands in the row of board actions, which is drawn over the work alone: switching to the
        // archive steps that whole block aside, so the button cannot offer to archive the archive.
        var workBlock = view.IndexOf("None of it belongs to the archive", StringComparison.Ordinal);
        var actions = view.IndexOf("Class=\"aiko-actions\"", StringComparison.Ordinal);
        var button = view.IndexOf("Loc.Get(\"ArchiveFinished\")", StringComparison.Ordinal);
        var archiveList = view.IndexOf("@if (ArchiveOnly)", StringComparison.Ordinal);
        Assert.True(
            workBlock > 0 && actions > workBlock && button > actions,
            "the archive action belongs to the board's action row, which the archive view steps aside");
        Assert.True(
            archiveList > button,
            "the action is offered over the work, above the archive's own list");

        // The verdict is the daemon's: the screen sends no list of the cards it believes are finished, and the
        // route it calls is the one that asks the question.
        Assert.Contains("cards/archive-finished", view, StringComparison.Ordinal);
        Assert.Contains("new ArchiveFinishedCardsRequest()", view, StringComparison.Ordinal);
        Assert.Contains("ArchiveFinishedCardsResponse", view, StringComparison.Ordinal);
        // ... and it says what became of every card the gate would not take.
        Assert.Contains("ArchiveFinishedPartial", view, StringComparison.Ordinal);
        Assert.Contains("result!.Refused.Select(item => item.CardId)", view, StringComparison.Ordinal);
        Assert.Contains("await State.LoadBoardAsync();", view, StringComparison.Ordinal);

        // Every key the button and its result line ask for exists in both dictionaries.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "ArchiveFinished", "ArchiveFinishedDone", "ArchiveFinishedPartial", "ArchiveFinishedFailed"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>A card standing in one stage, for the counts that read cards and nothing else.</summary>
    private static Card CardIn(string id, string kind, string stageId) => new(
        new CardReference("p1", id),
        kind,
        id,
        kind.ToLowerInvariant(),
        stageId,
        Revision: 1,
        OwnPriority: 0m,
        DeclaredScopeFiles: [],
        ActualChangedFiles: [],
        Metadata: new Dictionary<string, string>(StringComparer.Ordinal));

    [Fact]
    public void The_comment_box_sits_above_the_newest_first_feed()
    {
        var root = FindRepositoryRoot();
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        // A new note is shown at the top of the feed, so the box that writes it is written above the feed:
        // typing no longer means scrolling to the bottom of the discussion first.
        var input = inspector.IndexOf("LeaveTaskNote", StringComparison.Ordinal);
        var feed = inspector.IndexOf("_discussion.OrderByDescending", StringComparison.Ordinal);
        Assert.True(input >= 0 && feed >= 0, "The discussion input and its feed should both be in the tab.");
        Assert.True(
            input < feed,
            "The note box is written before the newest-first feed, so a new note lands directly under it.");
    }

    [Fact]
    public void A_discussion_note_is_rendered_as_sanitized_markdown_that_scrolls_inside_the_note()
    {
        var root = FindRepositoryRoot();
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));
        var css = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "wwwroot", "css", "app.css"));

        // Agents write their notes in markdown; the body is no longer printed as it was typed.
        Assert.DoesNotContain("@note.Body</span>", inspector, StringComparison.Ordinal);
        Assert.Contains("<FlareMarkdown Value=\"@note.Body\"", inspector, StringComparison.Ordinal);
        // Notes come from outside, so the sanitizer is never switched off.
        Assert.DoesNotContain("SanitizeHtml=\"false\"", inspector, StringComparison.Ordinal);
        // The note may shrink below a wide table or code block, so those scroll inside it, not the page.
        Assert.Contains("aiko-note", inspector, StringComparison.Ordinal);
        Assert.Matches(@"\.aiko-note\s*\{[^}]*min-width:\s*0", css);
    }

    [Fact]
    public void The_board_filters_types_by_a_group_of_switches_and_asks_about_the_answer_beside_them()
    {
        var root = FindRepositoryRoot();
        var view = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));

        // The types are a group of switches, one per type: the menu with its caption is gone rather than left
        // behind the group, and a press reports the state instead of flipping it.
        Assert.DoesNotContain("FlareMenu", view, StringComparison.Ordinal);
        Assert.DoesNotContain("FilterCaption", view, StringComparison.Ordinal);
        Assert.Contains("<FlareButtonGroup Size=\"ButtonSize.Sm\"", view, StringComparison.Ordinal);
        Assert.Contains("<FlareToggleButton Toggled=\"@IsPicked(option)\"", view, StringComparison.Ordinal);
        Assert.Contains("ToggledChanged=\"@(toggled => SetKindAsync(option, toggled))\"", view, StringComparison.Ordinal);

        // The answer filter is the second group and it stands after the type group.
        var types = view.IndexOf("AdditionalAttributes=\"@TypeFilterAttributes\"", StringComparison.Ordinal);
        var waiting = view.IndexOf("AdditionalAttributes=\"@WaitingFilterAttributes\"", StringComparison.Ordinal);
        Assert.True(types > 0, "The type filter should be a group with its own accessible name.");
        Assert.True(waiting > types, "The answer filter should stand after the type filter.");
        Assert.Contains("<FlareButtonGroup Connected=\"true\"", view, StringComparison.Ordinal);

        // A section reads the board's cards itself, so the board hands over the set it is showing - or a filter
        // would hide cards from the counters and still draw their columns.
        Assert.Contains("VisibleCardIds=\"@VisibleCardIds\"", view, StringComparison.Ordinal);
        Assert.Contains(
            "!WaitingOnly || _waitingCards.Contains(card.Reference.CardId)",
            view,
            StringComparison.Ordinal);
        var section = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardSection.razor"));
        Assert.Contains(
            "public IReadOnlySet<string>? VisibleCardIds { get; set; }",
            section,
            StringComparison.Ordinal);
        Assert.Contains("VisibleCardIds.Contains(card.Reference.CardId)", section, StringComparison.Ordinal);

        // Both dictionaries carry the new keys and no longer carry the ones the menu used.
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            Assert.Contains("name=\"BoardWaitingFilterAll\"", resx, StringComparison.Ordinal);
            Assert.Contains("name=\"BoardWaitingFilterWaiting\"", resx, StringComparison.Ordinal);
            Assert.Contains("name=\"BoardWaitingFilter\"", resx, StringComparison.Ordinal);
            Assert.DoesNotContain("name=\"CombinedNav\"", resx, StringComparison.Ordinal);
            Assert.DoesNotContain("name=\"BoardTypesPicked\"", resx, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_card_page_moves_a_card_through_its_stages_with_three_explicit_actions()
    {
        var root = FindRepositoryRoot();
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardPage.razor"));

        // One move, three destinations: the request is assembled in a single function, so forward, back and
        // "close the card" cannot drift into three descriptions of one PUT.
        Assert.Contains("private async Task MoveToAsync(StageDefinition stage)", page, StringComparison.Ordinal);
        Assert.Contains("new MoveCardRequest(stage.Id, card.Revision)", page, StringComparison.Ordinal);
        Assert.Contains("cards/{Uri.EscapeDataString(card.Reference.CardId)}/stage", page, StringComparison.Ordinal);
        Assert.Contains("OnClick=\"() => MoveToAsync(previous)\"", page, StringComparison.Ordinal);
        Assert.Contains("OnClick=\"() => MoveToAsync(next)\"", page, StringComparison.Ordinal);
        Assert.Contains("OnClick=\"() => MoveToAsync(last)\"", page, StringComparison.Ordinal);

        // The neighbours come from the workflow's own order, and the stage's state from the runs the
        // snapshot carries - the same reading the board draws a column with.
        Assert.Contains("private StageDefinition? PreviousStage", page, StringComparison.Ordinal);
        Assert.Contains("private StageDefinition? NextStage", page, StringComparison.Ordinal);
        Assert.Contains("StageStateView.Of(State.Board?.StageRuns", page, StringComparison.Ordinal);

        // Forward is offered only from a finished stage, and the refusal is a sentence rather than a dead
        // button: the stage's own name says what has to finish first.
        Assert.Contains(
            "private bool CanAdvance => CurrentStageState == StageState.Completed",
            page,
            StringComparison.Ordinal);
        Assert.Contains("Disabled=\"@(!CanAdvance)\"", page, StringComparison.Ordinal);
        Assert.Contains("Loc.Format(\"StageActionNextNeedsFinished\", StageCaption)", page, StringComparison.Ordinal);

        // The card's own actions stand together in one group.
        Assert.Contains("<FlareButtonGroup Connected=\"true\">", page, StringComparison.Ordinal);

        // And the board keeps its free drag: this changed the card page, not the way a person moves cards
        // on the board.
        var board = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));
        Assert.Contains(
            "private async Task MoveCardAsync(string kind, BoardCardMove move)",
            board,
            StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[] { "StageActionPrevious", "StageActionNext", "StageActionNextNeedsFinished" })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_project_memory_screen_lists_searches_and_saves_what_the_agent_reads()
    {
        var root = FindRepositoryRoot();
        var rail = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));
        var page = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "MemoryPage.razor"));

        // The screen owns the route, and the rail leads to it in the project's own group: a screen with no
        // way in is a screen nobody has, and a link assembled anywhere else drifts.
        Assert.Contains("@page \"/p/{ProjectId}/memory\"", page, StringComparison.Ordinal);
        Assert.Contains("SectionHref(open.Handle, \"memory\")", rail, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"ProjectMemoryNav\")", rail, StringComparison.Ordinal);

        // It reads the three things the daemon exposes: the listing, the search, and one document...
        Assert.Contains("/memory", page, StringComparison.Ordinal);
        Assert.Contains("/search?q=", page, StringComparison.Ordinal);
        Assert.Contains("/document?path=", page, StringComparison.Ordinal);

        // ...writes through the same path an agent's tool writes through, and can take a document back...
        Assert.Contains("new StoreMemoryRequest(path, _content)", page, StringComparison.Ordinal);
        Assert.Contains("Http.DeleteAsync", page, StringComparison.Ordinal);

        // ...reuses the editor the rest of the cockpit already draws long text with...
        Assert.Contains("<PromptField", page, StringComparison.Ordinal);
        Assert.Contains("ValueChanged=\"value => _content = value\"", page, StringComparison.Ordinal);

        // ...and shows the daemon's own sentence rather than a status code.
        Assert.Contains("ReadFromJsonAsync<ErrorResponse>", page, StringComparison.Ordinal);
        Assert.Contains("<FlareAlert", page, StringComparison.Ordinal);

        // The listing is what a person chooses a document by, so it carries the path, the size and the date.
        Assert.Contains("MemoryDocumentSummary", page, StringComparison.Ordinal);
        Assert.Contains("LastModifiedAt.ToLocalTime()", page, StringComparison.Ordinal);

        // Every caption the rail and the screen use exists in both languages.
        string[] keys =
        [
            "ProjectMemoryNav",
            "ProjectMemoryTitle",
            "ProjectMemoryHint",
            "ProjectMemoryNone",
            "ProjectMemoryDocuments",
            "ProjectMemorySearchLabel",
            "ProjectMemorySearchPlaceholder",
            "ProjectMemorySearchAction",
            "ProjectMemorySearchResults",
            "ProjectMemorySearchEmpty",
            "ProjectMemoryNew",
            "ProjectMemoryNewHint",
            "ProjectMemoryPathLabel",
            "ProjectMemoryPathPlaceholder",
            "ProjectMemoryEditor",
            "ProjectMemoryContent",
            "ProjectMemoryOpen",
            "ProjectMemorySave",
            "ProjectMemoryDelete",
            "ProjectMemorySaved",
            "ProjectMemoryDeleted",
            "ProjectMemorySize"
        ];
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in keys)
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_artifact_tab_shows_a_tree_with_an_import_button_and_the_selected_file_actions()
    {
        var root = FindRepositoryRoot();
        var editor = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "ArtifactEditor.razor"));
        var tree = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "ArtifactTree.razor"));

        // The files are a tree on the left, built by a recursive Flare tree rather than a tab bar.
        Assert.Contains("<FlareTreeView AriaLabel=\"@Loc.Get(\"ArtifactsTitle\")\">", editor, StringComparison.Ordinal);
        Assert.Contains("<ArtifactTree Nodes=\"Tree\"", editor, StringComparison.Ordinal);
        Assert.Contains("<FlareTreeItem", tree, StringComparison.Ordinal);
        Assert.Contains("<ArtifactTree Nodes=\"node.Children\"", tree, StringComparison.Ordinal);
        Assert.DoesNotContain("<FlareTabs", editor, StringComparison.Ordinal);
        Assert.True(
            editor.IndexOf("aiko-artifacts__tree", StringComparison.Ordinal) <
            editor.IndexOf("aiko-artifacts__editor", StringComparison.Ordinal),
            "The tree column is written before the editor column.");

        // "+" imports any file: the Flare upload button is the picker, and its callback posts the bytes.
        Assert.Contains("<FlareFileUploadButton", editor, StringComparison.Ordinal);
        Assert.Contains("OnFilesChanged=\"ImportFilesAsync\"", editor, StringComparison.Ordinal);
        Assert.Contains("MaterialDesign3Icons.Regular.Add", editor, StringComparison.Ordinal);
        Assert.Contains("/artifact/import", editor, StringComparison.Ordinal);
        Assert.Contains("OverwriteImportConfirm", editor, StringComparison.Ordinal);

        // The old Markdown-only creation field is gone, together with the tabs it lived beside.
        Assert.DoesNotContain("NewMarkdown", editor, StringComparison.Ordinal);
        Assert.DoesNotContain("AddDocument", editor, StringComparison.Ordinal);
        Assert.DoesNotContain("_newPath", editor, StringComparison.Ordinal);

        // The rendered Markdown is a toggle, and the button says which surface is showing.
        Assert.Contains("<FlareMarkdown Value=\"@_content\"", editor, StringComparison.Ordinal);
        Assert.Contains("AriaPressed=\"@_preview\"", editor, StringComparison.Ordinal);
        Assert.Contains("_preview = !_preview", editor, StringComparison.Ordinal);
        Assert.Contains("Disabled=\"@(!IsMarkdownPath(selected))\"", editor, StringComparison.Ordinal);
        Assert.Contains("_preview = IsMarkdownPath(path)", editor, StringComparison.Ordinal);
        Assert.Contains("_preview = IsMarkdownPath(_selectedPath)", editor, StringComparison.Ordinal);

        // The two opens ask the daemon, because the browser cannot start a local program; the download is a
        // plain link to the daemon's own URL.
        Assert.Contains("MaterialDesign3Icons.Regular.FolderOpen", editor, StringComparison.Ordinal);
        Assert.Contains("MaterialDesign3Icons.Regular.Code", editor, StringComparison.Ordinal);
        Assert.Contains(
            "OpenArtifactAsync(selected, ArtifactOpenTarget.Explorer)",
            editor,
            StringComparison.Ordinal);
        Assert.Contains(
            "OpenArtifactAsync(selected, ArtifactOpenTarget.VisualStudioCode)",
            editor,
            StringComparison.Ordinal);
        Assert.Contains("/artifact/open", editor, StringComparison.Ordinal);
        Assert.Contains("/artifact/download", editor, StringComparison.Ordinal);
        Assert.Contains("Href=\"@DownloadUrl(selected)\"", editor, StringComparison.Ordinal);

        // Every caption the tab uses exists in both languages.
        string[] keys =
        [
            "MarkdownPreview", "OpenInExplorer", "OpenInVisualStudio", "OpenArtifactFailed", "Download",
            "FilesTitle", "ImportFile", "ImportDone", "ImportCancelled", "ImportTooLarge", "ImportFailed",
            "OverwriteImportConfirm", "BinaryFileHint", "ArtifactsEmpty"
        ];
        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in keys)
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void A_render_failure_keeps_the_shell_and_every_route_starts_at_an_h1()
    {
        var root = FindRepositoryRoot();

        // The page sits inside a boundary: a thrown render or interop call shows a localized panel with a
        // working Retry instead of leaving a dead tab.
        var layout = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));
        Assert.Contains("<ErrorBoundary", layout, StringComparison.Ordinal);
        Assert.Contains("RecoverFromError", layout, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"InterfaceErrorTitle\")", layout, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"Retry\")", layout, StringComparison.Ordinal);

        // The selected size is a pressed toggle, not only a painted class.
        var settings = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "SettingsEditor.razor"));
        Assert.Contains("aria-pressed=\"@(picked ? \"true\" : \"false\")\"", settings, StringComparison.Ordinal);

        // The two surfaces whose inner control has no outline draw focus on the row itself.
        var css = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "wwwroot", "css", "app.css"));
        Assert.Contains(".aiko-code-row:focus-within", css, StringComparison.Ordinal);
        Assert.Contains(".aiko-terminal:focus-within", css, StringComparison.Ordinal);
        Assert.Contains(".aiko-visually-hidden", css, StringComparison.Ordinal);

        // FocusOnNavigate targets h1; every routed page must render one. The two settings routes delegate
        // their heading to SettingsEditor, which has its own h1.
        var routed = Directory
            .EnumerateFiles(Path.Combine(root, "src", "Aiko.Pwa", "Pages"), "*.razor")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "Aiko.Pwa", "Layout"), "*.razor"))
            .Where(path => Regex.IsMatch(File.ReadAllText(path), @"^@page\b", RegexOptions.Multiline))
            .ToArray();
        Assert.NotEmpty(routed);
        var missing = routed
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return !text.Contains("<h1", StringComparison.Ordinal) &&
                       !text.Contains("Element=\"h1\"", StringComparison.Ordinal) &&
                       !text.Contains("<SettingsEditor", StringComparison.Ordinal);
            })
            .Select(Path.GetFileName)
            .ToArray();
        Assert.True(
            missing.Length == 0,
            $"These routed pages render no h1: {string.Join(", ", missing)}");
    }

    [Fact]
    public void The_activity_calendar_reads_its_dates_and_counts_without_hover()
    {
        var root = FindRepositoryRoot();
        var calendar = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "ActivityCalendar.razor"));

        // The heat map alone is a picture with title tooltips; the same cells are also a real table, so a
        // keyboard or screen-reader reader gets every date and count without hovering a square.
        Assert.Contains("aiko-visually-hidden", calendar, StringComparison.Ordinal);
        Assert.Contains("<table>", calendar, StringComparison.Ordinal);
        Assert.Contains("<caption>", calendar, StringComparison.Ordinal);
        Assert.Contains("foreach (var cell in _cells)", calendar, StringComparison.Ordinal);
        // The hidden table must not add a tab stop per cell.
        Assert.DoesNotContain("tabindex", calendar, StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[] { "ActivityDate", "ActivityCount" })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_board_keeps_the_projects_workflow_order_instead_of_sorting_by_title()
    {
        var root = FindRepositoryRoot();
        var view = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "WorkflowInspector.razor"));
        var requests = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Contracts", "PwaRequests.cs"));

        // The snapshot carries the project's order (explicit board order, then document order). A second
        // alphabetical sort here is what used to turn "Projects, Tasks, Works" into "Tasks, Projects, Works".
        Assert.DoesNotContain("OrderBy(workflow => workflow.Title", view, StringComparison.Ordinal);
        Assert.Contains("State.Board?.Workflows.ToArray()", view, StringComparison.Ordinal);

        // The order is configurable from the workflow editor and travels in both write requests.
        Assert.Contains("CardTypeOrder", inspector, StringComparison.Ordinal);
        Assert.Contains("Order = _workflowOrder", inspector, StringComparison.Ordinal);
        Assert.Contains("int? Order = null", requests, StringComparison.Ordinal);

        // Every screen that replaces a workflow sends the order it read: one that dropped the field would
        // return the type to document order the next time someone saved it there.
        foreach (var page in new[] { "WorkflowPage.razor", "AppSettingsPage.razor", "ProjectSettingsPage.razor" })
        {
            var markup = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Pages", page));
            Assert.Contains("workflow.Order", markup, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_refusal_shows_the_daemons_reason_and_survives_the_reload()
    {
        var root = FindRepositoryRoot();
        var board = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));
        var layout = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));
        var failure = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Services", "ApiFailure.cs"));

        // The daemon's own words travel through one reader instead of EnsureSuccessStatusCode, whose text in
        // WASM is a resource key such as "net_http_message_not_success_statuscode_reason, 409".
        Assert.Contains("ErrorResponse", failure, StringComparison.Ordinal);
        Assert.Contains("DaemonConflict", failure, StringComparison.Ordinal);
        Assert.Contains("DaemonUnavailable", failure, StringComparison.Ordinal);
        Assert.Contains("ApiFailure.ReadAsync", board, StringComparison.Ordinal);
        Assert.Contains("ApiFailure.ReadAsync", inspector, StringComparison.Ordinal);
        Assert.DoesNotContain("response.EnsureSuccessStatusCode()", board, StringComparison.Ordinal);

        // A successful board reload clears the shell's message, so the action's refusal is reported after the
        // reload rather than before it.
        var reload = board.LastIndexOf("await State.LoadBoardAsync();", StringComparison.Ordinal);
        var report = board.LastIndexOf("await State.ReportErrorAsync(failure);", StringComparison.Ordinal);
        Assert.True(reload >= 0 && report > reload, "The refusal must be reported after the board is re-read.");

        // The banner names what failed and offers both ways out.
        Assert.Contains("ActionFailedTitle", layout, StringComparison.Ordinal);
        Assert.Contains("RetryAfterErrorAsync", layout, StringComparison.Ordinal);
        Assert.Contains("DismissErrorAsync", layout, StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "DaemonNotFound", "DaemonConflict", "DaemonForbidden",
                         "DaemonUnavailable", "ActionFailedTitle", "Dismiss"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_backlog_ranks_by_the_same_effective_priority_as_the_board()
    {
        var root = FindRepositoryRoot();
        var backlog = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BacklogPage.razor"));
        var section = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardSection.razor"));
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));
        var helper = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Services", "CardPriorityView.cs"));

        // One projection, three screens: the backlog no longer shows the own value under the priority label
        // while the board shows the effective one.
        Assert.Contains("EffectiveByCard", helper, StringComparison.Ordinal);
        Assert.Contains("PriorityCalculator.ManualScore", helper, StringComparison.Ordinal);
        Assert.Contains("CardPriorityView.EffectiveByCard", backlog, StringComparison.Ordinal);
        Assert.Contains(
            "OrderByDescending(card => CardPriorityView.Effective(card, _priorities))",
            backlog,
            StringComparison.Ordinal);
        Assert.Contains("ThenBy(card => card.Reference.CardId", backlog, StringComparison.Ordinal);
        Assert.Contains("PriorityScore(item)", backlog, StringComparison.Ordinal);
        Assert.Contains("Loc.Get(\"EffectivePriority\")", backlog, StringComparison.Ordinal);
        Assert.DoesNotContain("OrderByDescending(card => card.OwnPriority)", backlog, StringComparison.Ordinal);
        // The section order is the project's workflow order, not the alphabet of translated titles.
        Assert.DoesNotContain("OrderBy(workflow => workflow.Title", backlog, StringComparison.Ordinal);
        Assert.Contains("CardPriorityView", section, StringComparison.Ordinal);
        Assert.Contains("CardPriorityView", inspector, StringComparison.Ordinal);
    }

    [Fact]
    public void Release_pages_open_their_project_and_place_commands_in_it()
    {
        var root = FindRepositoryRoot();
        var release = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "ReleasePage.razor"));
        var record = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "ReleaseRecordPage.razor"));
        var board = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "BoardView.razor"));
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));
        var state = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Services", "WorkspaceState.cs"));

        // Opening a release screen opens its project, so a reload or a jump from another board cannot leave
        // the rail (and the command queue) pointing at the previous one.
        Assert.Contains("await State.EnsureProjectAsync(Handle);", release, StringComparison.Ordinal);
        Assert.Contains("await State.EnsureProjectAsync(Handle);", record, StringComparison.Ordinal);

        // The command carries its project explicitly; the shell's selected project is no longer consulted.
        Assert.Contains("State.PlaceCommandAsync(Handle,", release, StringComparison.Ordinal);
        Assert.Contains("State.PlaceCommandAsync(ProjectId,", board, StringComparison.Ordinal);
        Assert.Contains(
            "State.PlaceCommandAsync(Card.Reference.ProjectId,",
            inspector,
            StringComparison.Ordinal);
        Assert.Contains(
            "public async Task<CardCommand?> PlaceCommandAsync(string projectId, PlaceCommandRequest request)",
            state,
            StringComparison.Ordinal);
        var start = state.IndexOf(
            "public async Task<CardCommand?> PlaceCommandAsync", StringComparison.Ordinal);
        var end = state.IndexOf("public ", start + 10, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedProjectId", state[start..end], StringComparison.Ordinal);
    }

    [Fact]
    public void The_workflow_editor_separates_the_type_from_its_pipeline()
    {
        var root = FindRepositoryRoot();
        var inspector = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "Pages", "WorkflowInspector.razor"));
        var css = File.ReadAllText(
            Path.Combine(root, "src", "Aiko.Pwa", "wwwroot", "css", "app.css"));

        // Two sections behind one switch, named for a reader: the type's own fields, and its pipeline.
        Assert.Contains("WorkflowSections", inspector, StringComparison.Ordinal);
        Assert.Contains("WorkflowTypeSection", inspector, StringComparison.Ordinal);
        Assert.Contains("WorkflowStagesSection", inspector, StringComparison.Ordinal);
        Assert.Contains("_section == WorkflowSection.Type", inspector, StringComparison.Ordinal);
        Assert.Contains("_section == WorkflowSection.Stages", inspector, StringComparison.Ordinal);

        // The stage form sits beside the pipeline instead of opening over it.
        Assert.Contains("aiko-workflow-stages", inspector, StringComparison.Ordinal);
        Assert.Contains("aiko-workflow-stages__editor", inspector, StringComparison.Ordinal);
        Assert.Contains("SelectStage(card)", inspector, StringComparison.Ordinal);
        Assert.Contains("aria-current=", inspector, StringComparison.Ordinal);
        Assert.DoesNotContain("<FlareDrawer", inspector, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenStageDrawer", inspector, StringComparison.Ordinal);

        // Each section keeps the save button for what it edits.
        Assert.Contains("SaveTypeAsync", inspector, StringComparison.Ordinal);
        Assert.Contains("OnClick=\"SaveAsync\"", inspector, StringComparison.Ordinal);

        // Two columns on the wide screen, one column below 60rem.
        Assert.Contains(".aiko-workflow-stages {", css, StringComparison.Ordinal);
        Assert.Contains(
            "grid-template-columns: minmax(16rem, 22rem) minmax(0, 1fr);",
            css,
            StringComparison.Ordinal);
        Assert.Contains("@media (max-width: 59.9375rem)", css, StringComparison.Ordinal);

        foreach (var resource in new[] { "Loc.resx", "Loc.ru.resx" })
        {
            var resx = File.ReadAllText(
                Path.Combine(root, "src", "Aiko.Pwa", "Resources", resource));
            foreach (var key in new[]
                     {
                         "WorkflowSections", "WorkflowTypeSection", "WorkflowStagesSection"
                     })
            {
                Assert.Contains($"name=\"{key}\"", resx, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Walks up from this assembly to the solution file, the same way the daemon fixture does.
    /// </summary>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(RazorMarkupSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
