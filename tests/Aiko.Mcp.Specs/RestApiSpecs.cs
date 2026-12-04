using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Aiko.Mcp.Specs;

/// <summary>
/// The daemon's REST API as the PWA and external clients see it: status codes, error bodies and the
/// loopback/Host/Origin guard.
/// </summary>
/// <remarks>
/// This project is the daemon's integration suite: <see cref="McpSpecs"/> covers the MCP tool surface,
/// this class covers the transport underneath both it and the UI. It boots its own daemon through
/// <see cref="AikoServerFixture"/>, so `dotnet test Aiko.slnx` needs nothing prepared by hand.
/// </remarks>
public class RestApiSpecs(AikoServerFixture fixture) : IClassFixture<AikoServerFixture>
{
    private HttpClient CreateClient() => new() { BaseAddress = fixture.BaseUrl };

    [Fact]
    public async Task A_project_reports_which_agents_are_connected_to_it()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var created = await http.PostAsJsonAsync("/api/v1/projects/initialize", new { rootPath = root });
            created.EnsureSuccessStatusCode();
            var project = await created.Content.ReadFromJsonAsync<JsonElement>();
            var projectId = project.GetProperty("id").GetString();

            // The project-scoped half of the agent list: what this project has, which is a different fact from
            // what the machine has. A project nobody has connected an agent to therefore reports every adapter
            // as unconnected rather than omitting them.
            var connections = await http.GetFromJsonAsync<JsonElement>(
                $"/api/v1/projects/{projectId}/installation");
            Assert.True(connections.GetArrayLength() > 0);
            foreach (var connection in connections.EnumerateArray())
            {
                Assert.False(
                    connection.GetProperty("connected").GetBoolean(),
                    $"{connection.GetProperty("displayName").GetString()} is in a project nobody connected");
            }

            // An identifier nobody registered is a 404, not an empty list: the two mean different things.
            var unknown = await http.GetAsync("/api/v1/projects/no-such-project/installation");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Health_and_system_describe_the_daemon()
    {
        using var http = CreateClient();

        var health = await http.GetFromJsonAsync<JsonElement>("/health");
        Assert.Equal("healthy", health.GetProperty("status").GetString());

        var system = await http.GetFromJsonAsync<JsonElement>("/api/v1/system");
        Assert.Equal("Aiko", system.GetProperty("name").GetString());
        Assert.True(system.GetProperty("processId").GetInt32() > 0);
        Assert.StartsWith(
            "http://127.0.0.1:",
            system.GetProperty("baseUrl").GetString()!,
            StringComparison.Ordinal);

        // The version is the running binary's own, not a literal: a released build announces its tag, and
        // the build metadata suffix ("0.0.0-dev+abc1234") is trimmed for the reader.
        var serverDll = AikoServerFixture.FindRepositoryBinary("Aiko.Server", "Aiko.Server.dll");
        var expected = FileVersionInfo.GetVersionInfo(serverDll).ProductVersion ?? string.Empty;
        var plus = expected.IndexOf('+', StringComparison.Ordinal);
        if (plus > 0)
        {
            expected = expected[..plus];
        }

        var reported = system.GetProperty("version").GetString();
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Equal(expected, reported);
        // The literal this endpoint used to answer with, whatever the build actually was.
        Assert.NotEqual("0.1.0-dev", reported);
    }

    [Fact]
    public async Task Loopback_host_and_browser_origin_are_enforced()
    {
        using var http = CreateClient();

        // A Host header that is not loopback means something is proxying the daemon. Refuse it, or the
        // pairing code and the access token are reachable from wherever that proxy listens.
        using var foreignHost = new HttpRequestMessage(HttpMethod.Get, "/health");
        foreignHost.Headers.Host = "evil.example";
        using var hostResponse = await http.SendAsync(foreignHost);
        Assert.Equal(HttpStatusCode.BadRequest, hostResponse.StatusCode);

        // A page on another origin must not be able to read the API from the user's browser.
        using var remoteOrigin = new HttpRequestMessage(HttpMethod.Get, "/health");
        remoteOrigin.Headers.Add("Origin", "https://evil.example");
        using var originResponse = await http.SendAsync(remoteOrigin);
        Assert.Equal(HttpStatusCode.Forbidden, originResponse.StatusCode);

        // The PWA itself is served by the daemon, so its own origin stays allowed - and only that one
        // (BrowserBoundarySpecs covers another loopback port).
        using var localOrigin = new HttpRequestMessage(HttpMethod.Get, "/health");
        localOrigin.Headers.Add("Origin", fixture.BaseUrl.GetLeftPart(UriPartial.Authority));
        using var localResponse = await http.SendAsync(localOrigin);
        Assert.Equal(HttpStatusCode.OK, localResponse.StatusCode);
    }

    [Fact]
    public async Task Board_describes_the_initialized_project()
    {
        using var http = CreateClient();

        var board = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{fixture.ProjectId}/board");

        Assert.Equal(fixture.ProjectId, board.GetProperty("project").GetProperty("id").GetString());
        var workflowIds = board.GetProperty("workflows")
            .EnumerateArray()
            .Select(workflow => workflow.GetProperty("id").GetString())
            .ToArray();
        Assert.Contains("task", workflowIds);
        Assert.Contains("story", workflowIds);
        Assert.Equal(JsonValueKind.Array, board.GetProperty("cards").ValueKind);
        Assert.Equal(JsonValueKind.Array, board.GetProperty("relations").ValueKind);

        // An unknown project is a 404, not an empty board.
        using var missing = await http.GetAsync("api/v1/projects/nope/board");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Card_lifecycle_reports_conflicts_and_validation_failures()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        const string cardId = "REST-CARD-1";

        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind = "Task",
            title = "Rest card",
            workflowId = "task",
            stageId = "backlog",
            ownPriority = 2,
            declaredScopeFiles = new[] { "src/**" }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // The same id twice is a conflict, not a silent overwrite.
        using var duplicate = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind = "Task",
            title = "Rest card",
            workflowId = "task",
            stageId = "backlog",
            ownPriority = 2
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var updated = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Rest card updated",
            ownPriority = 3,
            declaredScopeFiles = new[] { "src/**" },
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(
            2,
            (await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt64());

        // A stale revision is a 409 that names both revisions, so a client can reload and retry.
        using var stale = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Rest card updated again",
            ownPriority = 3,
            declaredScopeFiles = Array.Empty<string>(),
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var staleBody = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, staleBody.GetProperty("expectedRevision").GetInt64());
        Assert.Equal(2, staleBody.GetProperty("actualRevision").GetInt64());

        // A stage the card's workflow does not define is a 400.
        using var badStage = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/stage",
            new { stageId = "nope", expectedRevision = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, badStage.StatusCode);

        using var moved = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/stage",
            new { stageId = "implementation", expectedRevision = 2 });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(
            3,
            (await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt64());

        // Moving a card that does not exist is a 404.
        using var unknown = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/REST-MISSING/stage",
            new { stageId = "implementation", expectedRevision = 1 });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var executions = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{project}/cards/{cardId}/executions");
        Assert.Equal(JsonValueKind.Array, executions.ValueKind);
    }

    [Fact]
    public async Task A_cards_request_is_recorded_once_and_its_description_explains_itself()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        var cardId = $"REST-TEXTS-{Guid.NewGuid():N}";

        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind = "Task",
            title = "Fix the dropdown",
            workflowId = "task",
            stageId = "backlog",
            ownPriority = 1,
            declaredScopeFiles = new[] { "src/**" },
            request = "the dropdown is empty on Fridays",
            requirements = "Make the dropdown list every value."
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(
            "the dropdown is empty on Fridays",
            (await created.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("metadata").GetProperty("request").GetString());

        // A description that actually changed is explained in the card's own feed, signed by the person.
        using var updated = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Fix the dropdown",
            ownPriority = 1,
            declaredScopeFiles = new[] { "src/**" },
            expectedRevision = 1,
            requirements = "Make the dropdown list every value, ordered.",
            requirementsReason = "the list was unsorted"
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(
            "Make the dropdown list every value, ordered.",
            (await updated.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("metadata").GetProperty("requirements").GetString());

        var discussion = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{project}/cards/{cardId}/discussion");
        var note = Assert.Single(discussion.EnumerateArray().ToArray());
        Assert.Equal("you", note.GetProperty("author").GetString());
        Assert.Contains(
            "the list was unsorted",
            note.GetProperty("body").GetString()!,
            StringComparison.Ordinal);

        // The board may still move a card by hand - that path is deliberately free of the pipeline rule - and
        // once the card is out of the backlog its request is a record rather than a description.
        using var moved = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/stage",
            new { stageId = "analysis", expectedRevision = 2 });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        using var changedRequest = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Fix the dropdown",
            ownPriority = 1,
            declaredScopeFiles = new[] { "src/**" },
            expectedRevision = 3,
            request = "something else entirely"
        });
        Assert.Equal(HttpStatusCode.Conflict, changedRequest.StatusCode);
        var refusal = (await changedRequest.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("message").GetString()!;
        Assert.Contains("fixed", refusal, StringComparison.Ordinal);
        Assert.Contains("analysis", refusal, StringComparison.Ordinal);

        // The requirements are the text that keeps changing, so the same call without a request goes through.
        using var laterRequirements = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}",
            new
            {
                title = "Fix the dropdown",
                ownPriority = 1,
                declaredScopeFiles = new[] { "src/**" },
                expectedRevision = 3,
                requirements = "Make the dropdown list every value, ordered, with a search box."
            });
        Assert.Equal(HttpStatusCode.OK, laterRequirements.StatusCode);
    }

    [Fact]
    public async Task Template_defaults_are_edited_through_the_api_and_bump_the_version()
    {
        using var http = CreateClient();

        using var before = await http.GetAsync("api/v1/templates/default");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var original = await before.Content.ReadFromJsonAsync<JsonElement>();
        var version = original.GetProperty("version").GetInt32();
        // The built-in template states its settings, not only its pipelines: a new project starts with the
        // standard scoring criteria and the size grid, not with an empty formula.
        var criteria = original.GetProperty("settings").GetProperty("priority").GetProperty("criteria");
        Assert.Equal(3, criteria.GetArrayLength());
        Assert.Equal("app-point", criteria[0].GetProperty("id").GetString());
        Assert.Equal("user-point", criteria[1].GetProperty("id").GetString());
        Assert.Equal("complete", criteria[2].GetProperty("id").GetString());
        Assert.Equal(3, original.GetProperty("workflows").GetArrayLength());
        // The execution defaults state the push policy next to the commit policy, so a project created from this
        // template answers both questions in one place.
        var execution = original.GetProperty("settings").GetProperty("execution");
        Assert.Equal("Deny", execution.GetProperty("sharedCheckoutCommitPolicy").GetString());
        Assert.Equal("Deny", execution.GetProperty("sharedCheckoutPushPolicy").GetString());

        // Settings and pipelines are written as two slices of the same document, so neither can clobber the
        // other: the version moves once per save, and the pipelines survive a settings write.
        using var saved = await http.PutAsJsonAsync("api/v1/templates/default/settings", new
        {
            schemaVersion = 1,
            priority = new
            {
                weights = new { taskWeight = 0.6m, parentWeight = 0.4m },
                criteria = Array.Empty<object>(),
                sizes = new[]
                {
                    new { id = "M", title = "M", description = "About a day.", coefficient = 1.0m }
                }
            }
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var afterSettings = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(version + 1, afterSettings.GetProperty("version").GetInt32());
        Assert.Equal(3, afterSettings.GetProperty("workflows").GetArrayLength());
        Assert.Equal(1, afterSettings.GetProperty("settings").GetProperty("priority")
            .GetProperty("sizes").GetArrayLength());

        var taskWorkflow = afterSettings.GetProperty("workflows").EnumerateArray()
            .Single(workflow => string.Equals(
                workflow.GetProperty("id").GetString(),
                "task",
                StringComparison.Ordinal));
        var workflowId = taskWorkflow.GetProperty("id").GetString();
        var revision = taskWorkflow.GetProperty("revision").GetInt64();
        using var workflowSaved = await http.PutAsJsonAsync(
            $"api/v1/templates/default/workflows/{workflowId}",
            new
            {
                title = "Tasks",
                expectedRevision = revision,
                stages = new object[]
                {
                    new
                    {
                        id = "backlog",
                        title = "Backlog",
                        order = 10,
                        instruction = "Clarify the request.",
                        allowedCardKinds = new[] { "Task" },
                        defaultAgentAdapterId = (string?)null,
                        requiredArtifacts = Array.Empty<object>(),
                        actionPolicies = new Dictionary<string, string>(),
                        validationCommands = new[] { "dotnet test --no-build" },
                        skillsBeforeInstruction = new[] { "aiko-memory" },
                        skillsAfterInstruction = new[] { "aiko-report" }
                    },
                    new
                    {
                        id = "done",
                        title = "Done",
                        order = 20,
                        instruction = "Record the outcome.",
                        allowedCardKinds = new[] { "Task" },
                        defaultAgentAdapterId = (string?)null,
                        requiredArtifacts = Array.Empty<object>(),
                        actionPolicies = new Dictionary<string, string>()
                    }
                }
            });
        Assert.Equal(HttpStatusCode.OK, workflowSaved.StatusCode);
        var afterWorkflow = await workflowSaved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(version + 2, afterWorkflow.GetProperty("version").GetInt32());
        // The settings written a moment ago are still there: one version, two slices.
        Assert.Equal(0.6m, afterWorkflow.GetProperty("settings").GetProperty("priority")
            .GetProperty("weights").GetProperty("taskWeight").GetDecimal());

        // A template that does not exist is a 404 rather than a created one.
        using var missing = await http.PutAsJsonAsync("api/v1/templates/nope/settings", new { schemaVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_template_carries_an_initialization_instruction()
    {
        using var http = CreateClient();

        using var saved = await http.PutAsJsonAsync(
            "api/v1/templates/default",
            new { initializationInstruction = "Create src/, tests/ and docs/." });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var template = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            "Create src/, tests/ and docs/.",
            template.GetProperty("initializationInstruction").GetString());

        // A field left out keeps what the template already has, an empty value clears it: the two answers
        // differ, which is what makes "remove the instruction" expressible.
        using var kept = await http.PutAsJsonAsync("api/v1/templates/default", new { name = (string?)null });
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        var afterKept = await kept.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            "Create src/, tests/ and docs/.",
            afterKept.GetProperty("initializationInstruction").GetString());

        using var cleared = await http.PutAsJsonAsync(
            "api/v1/templates/default",
            new { initializationInstruction = string.Empty });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var afterClear = await cleared.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, afterClear.GetProperty("initializationInstruction").ValueKind);
    }

    [Fact]
    public async Task A_project_captures_a_template_and_switches_to_one()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        var templateId = $"rest-capture-{Guid.NewGuid():N}";

        // Capturing the project is what the project settings screen's "create template" button does: the
        // project's workflows, projections and settings become a set other projects can start from.
        using var captured = await http.PostAsJsonAsync(
            "api/v1/templates/from-project",
            new { projectId = project, templateId, name = "Rest capture" });
        Assert.Equal(HttpStatusCode.OK, captured.StatusCode);
        var template = await captured.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(templateId, template.GetProperty("id").GetString());
        Assert.NotEmpty(template.GetProperty("workflows").EnumerateArray());

        // Capturing onto an id that is taken is a conflict, not a silent overwrite.
        using var duplicate = await http.PostAsJsonAsync(
            "api/v1/templates/from-project",
            new { projectId = project, templateId, name = "Rest capture" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // Switching the project to that set rewrites its workflow files and keeps its cards - which is
        // what the "change workflow" button does.
        using var applied = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/apply-template",
            new { templateId });
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);

        // A set that does not exist is a 404, not a silent no-op.
        using var missing = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/apply-template",
            new { templateId = "nope" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_card_type_is_renamed_only_while_it_has_no_cards()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var originalId = $"epic{suffix}";
        var kind = $"Epic{suffix}";
        var renamedId = $"theme{suffix}";

        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/workflows", new
        {
            id = originalId,
            title = "Epics",
            stages = new object[]
            {
                new
                {
                    id = "backlog", title = "Backlog", order = 10, instruction = "Clarify the epic.",
                    allowedCardKinds = new[] { kind }, defaultAgentAdapterId = (string?)null,
                    requiredArtifacts = Array.Empty<object>(), actionPolicies = new Dictionary<string, string>()
                },
                new
                {
                    id = "done", title = "Done", order = 20, instruction = "Record the epic.",
                    allowedCardKinds = new[] { kind }, defaultAgentAdapterId = (string?)null,
                    requiredArtifacts = Array.Empty<object>(), actionPolicies = new Dictionary<string, string>()
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // Renaming the type's id, which is its identity, is a deliberate move the daemon carries out.
        using var renamed = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/workflows/{originalId}/rename",
            new { newId = renamedId });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(
            renamedId,
            (await renamed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());

        var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/board");
        var workflowIds = board.GetProperty("workflows").EnumerateArray()
            .Select(workflow => workflow.GetProperty("id").GetString())
            .ToArray();
        Assert.Contains(renamedId, workflowIds);
        Assert.DoesNotContain(originalId, workflowIds);

        // An id another type already holds is a conflict, not a merge.
        using var duplicate = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/workflows/{renamedId}/rename",
            new { newId = "task" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // A type that has a card is refused: the card would be left under the old id.
        var cardId = $"THEME-{Guid.NewGuid():N}"[..12];
        using var card = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind,
            title = "First theme",
            workflowId = renamedId,
            stageId = "backlog",
            ownPriority = 1,
            declaredScopeFiles = Array.Empty<string>()
        });
        Assert.Equal(HttpStatusCode.Created, card.StatusCode);

        using var blocked = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/workflows/{renamedId}/rename",
            new { newId = $"other{suffix}" });
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
    }

    [Fact]
    public async Task A_project_answers_to_its_readable_handle()
    {
        using var http = CreateClient();

        var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{fixture.ProjectId}/board");
        var slug = board.GetProperty("project").GetProperty("slug").GetString();
        Assert.False(string.IsNullOrWhiteSpace(slug));

        // Every project route resolves the readable handle, which is what the UI links with, while the id
        // keeps working - links saved before slugs existed still open.
        using var bySlug = await http.GetAsync($"api/v1/projects/{slug}/board");
        Assert.Equal(HttpStatusCode.OK, bySlug.StatusCode);
        var bySlugBoard = await bySlug.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            fixture.ProjectId,
            bySlugBoard.GetProperty("project").GetProperty("id").GetString());

        // The cards are projected under the project's id, so a board read by the handle has to resolve it:
        // otherwise the project answers 200 with an empty board while its cards sit in the projection, and
        // the card the UI just created cannot be opened.
        var cardId = $"HANDLE-{Guid.NewGuid():N}";
        using var created = await http.PostAsJsonAsync($"api/v1/projects/{slug}/cards", new
        {
            cardId,
            kind = "Task",
            title = "A card the handle can find",
            ownPriority = 1,
            declaredScopeFiles = Array.Empty<string>()
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var afterCreate = await http.GetAsync($"api/v1/projects/{slug}/board");
        Assert.Equal(HttpStatusCode.OK, afterCreate.StatusCode);
        var afterCreateBoard = await afterCreate.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(
            afterCreateBoard.GetProperty("cards").EnumerateArray(),
            card => string.Equals(
                card.GetProperty("reference").GetProperty("cardId").GetString(),
                cardId,
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_project_can_add_its_own_card_type()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var typeId = $"theme{suffix}";
        var kind = $"Theme{suffix}";

        // A new type is a workflow of its own: the reserved backlog stage, at least one working stage and the
        // reserved done stage, with its own description, icon and colour. The id is unique per run - the default
        // template now ships an epic pipeline itself, so this spec states its own type instead of taking a name
        // the project has.
        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/workflows", new
        {
            id = typeId,
            title = "Themes",
            description = "A global card type that groups several stories.",
            icon = "account-tree",
            color = "primary",
            stages = new object[]
            {
                new
                {
                    id = "backlog",
                    title = "Backlog",
                    order = 10,
                    instruction = "Clarify the epic.",
                    allowedCardKinds = new[] { kind },
                    defaultAgentAdapterId = (string?)null,
                    requiredArtifacts = Array.Empty<object>(),
                    actionPolicies = new Dictionary<string, string>(),
                    icon = "inbox",
                    color = "secondary"
                },
                new
                {
                    id = "in-progress",
                    title = "In progress",
                    order = 20,
                    instruction = "Work the epic.",
                    allowedCardKinds = new[] { kind },
                    defaultAgentAdapterId = (string?)null,
                    requiredArtifacts = Array.Empty<object>(),
                    actionPolicies = new Dictionary<string, string>(),
                    icon = "code",
                    color = "warning"
                },
                new
                {
                    id = "done",
                    title = "Done",
                    order = 30,
                    instruction = "Record the outcome.",
                    allowedCardKinds = new[] { kind },
                    defaultAgentAdapterId = (string?)null,
                    requiredArtifacts = Array.Empty<object>(),
                    actionPolicies = new Dictionary<string, string>(),
                    icon = "done-all",
                    color = "success"
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // The board reports the type with its own words and appearance, and its own pipeline.
        var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/board");
        var theme = board.GetProperty("workflows").EnumerateArray()
            .Single(workflow => workflow.GetProperty("id").GetString() == typeId);
        Assert.Equal(
            "A global card type that groups several stories.",
            theme.GetProperty("description").GetString());
        Assert.Equal("account-tree", theme.GetProperty("icon").GetString());
        Assert.Equal("primary", theme.GetProperty("color").GetString());
        Assert.Equal("inbox", theme.GetProperty("stages")[0].GetProperty("icon").GetString());

        // A card of the new type is created and moved like any built-in one.
        var cardId = $"THEME-{Guid.NewGuid():N}"[..12];
        using var card = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind,
            title = "First theme",
            workflowId = typeId,
            stageId = "backlog",
            ownPriority = 3,
            declaredScopeFiles = Array.Empty<string>()
        });
        Assert.Equal(HttpStatusCode.Created, card.StatusCode);

        using var moved = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/stage",
            new { stageId = "in-progress", expectedRevision = 1 });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        // Backlog is reserved: a pipeline that drops it is refused rather than saved.
        using var withoutBacklog = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/workflows/{typeId}",
            new
            {
                title = "Themes",
                expectedRevision = 1,
                stages = new object[]
                {
                    new
                    {
                        id = "in-progress",
                        title = "In progress",
                        order = 10,
                        instruction = "Work the epic.",
                        allowedCardKinds = new[] { kind },
                        defaultAgentAdapterId = (string?)null,
                        requiredArtifacts = Array.Empty<object>(),
                        actionPolicies = new Dictionary<string, string>()
                    }
                }
            });
        Assert.Equal(HttpStatusCode.BadRequest, withoutBacklog.StatusCode);

        // And so is a pipeline that puts something before it: a card enters its workflow in the backlog, so
        // no status may be ahead of it.
        using var beforeBacklog = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/workflows/{typeId}",
            new
            {
                title = "Themes",
                expectedRevision = 1,
                stages = new object[]
                {
                    new
                    {
                        id = "in-progress",
                        title = "In progress",
                        order = 10,
                        instruction = "Work the epic.",
                        allowedCardKinds = new[] { kind },
                        defaultAgentAdapterId = (string?)null,
                        requiredArtifacts = Array.Empty<object>(),
                        actionPolicies = new Dictionary<string, string>()
                    },
                    new
                    {
                        id = "backlog",
                        title = "Backlog",
                        order = 20,
                        instruction = "Clarify the epic.",
                        allowedCardKinds = new[] { kind },
                        defaultAgentAdapterId = (string?)null,
                        requiredArtifacts = Array.Empty<object>(),
                        actionPolicies = new Dictionary<string, string>()
                    }
                }
            });
        Assert.Equal(HttpStatusCode.BadRequest, beforeBacklog.StatusCode);

        // A type that still has cards is not removed, so nothing is stranded.
        using var removeWithCards = await http.DeleteAsync($"api/v1/projects/{project}/workflows/{typeId}");
        Assert.Equal(HttpStatusCode.BadRequest, removeWithCards.StatusCode);
    }


    [Fact]
    public async Task A_card_keeps_its_size_step_and_can_be_cleared()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        const string cardId = "REST-SIZE-1";

        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind = "Task",
            title = "Sized card",
            workflowId = "task",
            stageId = "backlog",
            ownPriority = 2,
            declaredScopeFiles = Array.Empty<string>(),
            size = "L"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(
            "L",
            (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("size").GetString());

        // A PUT replaces the editable fields, size included: omitting it clears the step, exactly as an
        // empty declared scope list replaces the scope. (The MCP tool is the one that treats an absent
        // size as "leave it alone", because an agent calls it with a subset of the fields.)
        using var updated = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Sized card updated",
            ownPriority = 3,
            declaredScopeFiles = Array.Empty<string>(),
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(
            JsonValueKind.Null,
            (await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("size").ValueKind);

        // Setting another step is the same field, and a blank value means no size rather than a step named
        // by whitespace.
        using var resized = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Sized card resized",
            ownPriority = 3,
            declaredScopeFiles = Array.Empty<string>(),
            expectedRevision = 2,
            size = "S"
        });
        Assert.Equal(HttpStatusCode.OK, resized.StatusCode);
        Assert.Equal(
            "S",
            (await resized.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("size").GetString());

        using var cleared = await http.PutAsJsonAsync($"api/v1/projects/{project}/cards/{cardId}", new
        {
            title = "Sized card cleared",
            ownPriority = 3,
            declaredScopeFiles = Array.Empty<string>(),
            expectedRevision = 3,
            size = " "
        });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(
            JsonValueKind.Null,
            (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("size").ValueKind);
    }

    [Fact]
    public async Task A_card_is_named_and_staged_by_aiko()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;

        // No id and no stage: Aiko names the card after its type and lands it in backlog.
        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            kind = "Task",
            title = "Aiko names this one",
            ownPriority = 2,
            declaredScopeFiles = new[] { "src/**" },
            requirements = "It must exist."
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var card = await created.Content.ReadFromJsonAsync<JsonElement>();
        var cardId = card.GetProperty("reference").GetProperty("cardId").GetString();
        Assert.StartsWith("TASK-", cardId, StringComparison.Ordinal);
        Assert.Equal("backlog", card.GetProperty("stageId").GetString());
        Assert.Equal("It must exist.", card.GetProperty("metadata").GetProperty("requirements").GetString());

        // A second card of the same type gets the next free id rather than colliding with the first.
        using var second = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            kind = "Task",
            title = "And this one too",
            ownPriority = 2,
            declaredScopeFiles = Array.Empty<string>()
        });
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondId = (await second.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("reference").GetProperty("cardId").GetString();
        Assert.NotEqual(cardId, secondId);

        // A card is born unelaborated, so naming another stage is rejected rather than honoured.
        using var premature = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            kind = "Task",
            title = "Starts too late",
            workflowId = "task",
            stageId = "implementation",
            ownPriority = 2
        });
        Assert.Equal(HttpStatusCode.BadRequest, premature.StatusCode);
    }

    [Fact]
    public async Task Artifacts_round_trip_and_reject_a_stale_version()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        const string cardId = "REST-ARTIFACT-1";

        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind = "Task",
            title = "Artifacts",
            workflowId = "task",
            stageId = "backlog",
            ownPriority = 1
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // A null version creates the file; the answer carries the version to write against next time.
        using var saved = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/artifact",
            new { path = "note.md", content = "# Note", expectedVersion = (string?)null });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString();
        Assert.False(string.IsNullOrWhiteSpace(version));

        var listed = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{project}/cards/{cardId}/artifacts");
        Assert.Contains(listed.EnumerateArray(), item => item.GetProperty("path").GetString() == "note.md");

        var read = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{project}/cards/{cardId}/artifact?path=note.md");
        Assert.Equal("# Note", read.GetProperty("content").GetString());

        using var overwritten = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/artifact",
            new { path = "note.md", content = "# Note 2", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, overwritten.StatusCode);

        // Writing again from the same starting version is a conflict: the file moved on.
        using var stale = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/cards/{cardId}/artifact",
            new { path = "note.md", content = "# Note 3", expectedVersion = version });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Reading a path that does not exist is a 404.
        using var missing = await http.GetAsync(
            $"api/v1/projects/{project}/cards/{cardId}/artifact?path=missing.md");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Workflow_update_validates_input_and_revisions()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;

        var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/board");
        var workflow = board.GetProperty("workflows")
            .EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "task");
        var revision = workflow.GetProperty("revision").GetInt64();
        var stages = workflow.GetProperty("stages").EnumerateArray().ToArray();

        // A workflow without stages is refused before anything is written.
        using var empty = await http.PutAsJsonAsync($"api/v1/projects/{project}/workflows/task", new
        {
            title = "Task",
            stages = Array.Empty<object>(),
            expectedRevision = revision
        });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        // An outdated revision is a 409.
        using var stale = await http.PutAsJsonAsync($"api/v1/projects/{project}/workflows/task", new
        {
            title = "Task",
            stages,
            expectedRevision = revision - 1
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Changing only the title keeps every stage and bumps the revision; the order the document was read
        // with travels with it, as a client replacing the document sends what it read.
        using var renamed = await http.PutAsJsonAsync($"api/v1/projects/{project}/workflows/task", new
        {
            title = "Task pipeline",
            stages,
            expectedRevision = revision,
            order = workflow.GetProperty("order").GetInt32()
        });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var renamedBody = await renamed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Task pipeline", renamedBody.GetProperty("title").GetString());
        Assert.Equal(workflow.GetProperty("order").GetInt32(), renamedBody.GetProperty("order").GetInt32());
        Assert.Equal(revision + 1, renamedBody.GetProperty("revision").GetInt64());

        // An unknown workflow is a 404.
        using var unknown = await http.PutAsJsonAsync($"api/v1/projects/{project}/workflows/nope", new
        {
            title = "Nope",
            stages,
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_workflow_document_in_the_shape_the_cli_sends_is_accepted()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;

        // The shape `aiko workflow set` builds: a stored workflow definition with `revision` named
        // `expectedRevision`. The CLI restates the daemon's request contract by field name, so this pins the
        // two ends together - a rename on either side has to fail here rather than quietly drop the field.
        var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/board");
        var workflow = board.GetProperty("workflows").EnumerateArray()
            .First(candidate => candidate.GetProperty("id").GetString() == "task");
        var revision = workflow.GetProperty("revision").GetInt64();

        using var saved = await http.PutAsJsonAsync(
            $"api/v1/projects/{project}/workflows/task",
            new
            {
                title = workflow.GetProperty("title").GetString(),
                stages = workflow.GetProperty("stages").Clone(),
                expectedRevision = revision,
                description = workflow.GetProperty("description").GetString(),
                icon = workflow.GetProperty("icon").GetString(),
                color = workflow.GetProperty("color").GetString(),
                blendsWithParent = workflow.GetProperty("blendsWithParent").GetBoolean(),
                order = workflow.GetProperty("order").GetInt32()
            });

        // Writing the document back unchanged is accepted, and the revision moves on: the body was read as
        // the update it is rather than ignored.
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var updated = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(revision + 1, updated.GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Settings_report_where_the_value_came_from()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;

        // The project was created from the base template, so it states its own settings and the view says so.
        var stated = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/settings");
        Assert.Equal("project", stated.GetProperty("executionSource").GetString());
        Assert.Equal(
            JsonValueKind.Object,
            stated.GetProperty("snapshot").ValueKind);

        using var projectLevel = await http.PutAsJsonAsync($"api/v1/projects/{project}/settings", new
        {
            schemaVersion = 1,
            execution = new
            {
                workspaceMode = "Worktree",
                maxConcurrentRuns = 1,
                scopeOverlapPolicy = "Deny",
                sharedCheckoutCommitPolicy = "Deny"
            }
        });
        Assert.Equal(HttpStatusCode.OK, projectLevel.StatusCode);

        // Now the project level wins, and the view says so.
        var overridden = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/settings");
        Assert.Equal("project", overridden.GetProperty("executionSource").GetString());
        Assert.Equal(
            1,
            overridden.GetProperty("effectiveExecution").GetProperty("maxConcurrentRuns").GetInt32());
        Assert.Equal(
            "Worktree",
            overridden.GetProperty("effectiveExecution").GetProperty("workspaceMode").GetString());
    }

    [Fact]
    public async Task The_launch_mode_round_trips_through_the_settings_document()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = await InitializeProjectAsync(http, root);

            using var saved = await http.PutAsJsonAsync(
                $"api/v1/projects/{project}/settings/document",
                new
                {
                    schemaVersion = 1,
                    launch = new { agentLaunchMode = "ManualConfirm" }
                });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

            var view = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/settings");
            Assert.Equal(
                "ManualConfirm",
                view.GetProperty("effectiveLaunch").GetProperty("agentLaunchMode").GetString());
            Assert.Equal("project", view.GetProperty("launchSource").GetString());

            // The launch section is a typed record like every other section: a field it does not define is a
            // refusal, not a value silently dropped.
            using var refused = await http.PutAsJsonAsync(
                $"api/v1/projects/{project}/settings/document",
                new
                {
                    schemaVersion = 1,
                    launch = new { agentLaunchMode = "ManualConfirm", automatic = true }
                });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task A_settings_document_round_trips_without_changing_the_file()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = await InitializeProjectAsync(http, root);
            var settingsFile = Path.Combine(root, ".aiko", "settings.json");
            var before = await File.ReadAllBytesAsync(settingsFile);

            // What the document route hands out is exactly what its PUT accepts: a client can read it,
            // change one value and send it back.
            var document = await http.GetFromJsonAsync<JsonElement>(
                $"api/v1/projects/{project}/settings/document");
            Assert.Equal(JsonValueKind.Object, document.GetProperty("execution").ValueKind);
            Assert.Equal(JsonValueKind.Object, document.GetProperty("priority").ValueKind);

            using var saved = await http.PutAsJsonAsync(
                $"api/v1/projects/{project}/settings/document",
                document);
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

            // The reproduction this card is about: a read-then-write round trip used to leave the project
            // with an empty settings document. The file now ends byte for byte as it began.
            Assert.Equal(before, await File.ReadAllBytesAsync(settingsFile));

            var view = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/settings");
            Assert.Equal("project", view.GetProperty("executionSource").GetString());
            Assert.Equal(JsonValueKind.Object, view.GetProperty("snapshot").GetProperty("execution").ValueKind);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task A_semantic_memory_search_is_refused_while_the_module_is_off()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = await InitializeProjectAsync(http, root);

            // A project states nothing about semantic search, so it is off - and asking for it is answered with a
            // refusal naming the reason, never with the word matches of the full-text search.
            using var refused = await http.GetAsync(
                $"api/v1/projects/{project}/memory/search?q=roof&mode=semantic");

            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var refusal = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("off", refusal.GetProperty("message").GetString()!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task An_unknown_memory_search_mode_is_refused()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = await InitializeProjectAsync(http, root);

            using var refused = await http.GetAsync(
                $"api/v1/projects/{project}/memory/search?q=roof&mode=bogus");

            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var refusal = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains(
                "Unknown search mode", refusal.GetProperty("message").GetString()!, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Putting_the_resolved_view_back_is_refused_and_leaves_the_settings_alone()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = await InitializeProjectAsync(http, root);
            var settingsFile = Path.Combine(root, ".aiko", "settings.json");
            var before = await File.ReadAllBytesAsync(settingsFile);

            // The most natural client mistake: read the settings, send the same body back. The view is not a
            // document, so the write is refused instead of quietly emptying the project.
            var view = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/settings");
            using var refused = await http.PutAsJsonAsync($"api/v1/projects/{project}/settings", view);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

            // The refusal names the field it did not understand, so the client can see what to send.
            var refusal = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("snapshot", refusal.GetProperty("message").GetString()!, StringComparison.Ordinal);

            Assert.Equal(before, await File.ReadAllBytesAsync(settingsFile));

            var after = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/settings");
            Assert.Equal("project", after.GetProperty("executionSource").GetString());
            Assert.Equal(JsonValueKind.Object, after.GetProperty("snapshot").GetProperty("execution").ValueKind);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task A_settings_document_that_misspells_a_field_is_refused()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = await InitializeProjectAsync(http, root);
            var settingsFile = Path.Combine(root, ".aiko", "settings.json");
            var before = await File.ReadAllBytesAsync(settingsFile);

            // A typo inside a section is the other half of the same trap: it binds, the value is dropped and
            // nothing says so. It is refused now, and the file keeps the settings it had.
            using var refused = await http.PutAsJsonAsync(
                $"api/v1/projects/{project}/settings/document",
                new
                {
                    schemaVersion = 1,
                    execution = new { workspaceMode = "Shared", maxConcurrentRun = 2 }
                });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal(before, await File.ReadAllBytesAsync(settingsFile));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Registers a throwaway project and answers with its id.</summary>
    private static async Task<string> InitializeProjectAsync(HttpClient http, string root)
    {
        var created = await http.PostAsJsonAsync("/api/v1/projects/initialize", new { rootPath = root });
        created.EnsureSuccessStatusCode();
        var project = await created.Content.ReadFromJsonAsync<JsonElement>();
        return project.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Agents_are_discovered()
    {
        using var http = CreateClient();

        var agents = await http.GetFromJsonAsync<JsonElement>("api/v1/agents");

        Assert.Equal(JsonValueKind.Array, agents.ValueKind);
        var ids = agents.EnumerateArray()
            .Select(agent => agent.GetProperty("id").GetString())
            .ToArray();
        Assert.Contains("claude-code", ids);
        Assert.Contains("codex", ids);
    }
    [Fact]
    public async Task Agent_connection_endpoints_report_the_state_they_produce()
    {
        using var http = CreateClient();

        // Connect: the answer carries the adapter as it is now plus the per-file outcome, so a UI needs
        // one round trip and cannot show a state older than the click.
        using var connected = await http.PostAsync("/api/v1/agents/cursor/installation", content: null);
        connected.EnsureSuccessStatusCode();
        var connectedBody = await connected.Content.ReadFromJsonAsync<JsonElement>();
        var connectedAdapter = connectedBody.GetProperty("adapter");
        Assert.Equal("cursor", connectedAdapter.GetProperty("id").GetString());
        var connectedScope = connectedAdapter.GetProperty("userScope");
        Assert.Equal(
            connectedScope.GetProperty("expectedFiles").GetInt32(),
            connectedScope.GetProperty("configuredFiles").GetInt32());

        // Disconnect: nothing of Aiko's is left in the user scope.
        using var disconnected = await http.DeleteAsync("/api/v1/agents/cursor/installation");
        disconnected.EnsureSuccessStatusCode();
        var disconnectedBody = await disconnected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            0,
            disconnectedBody
                .GetProperty("adapter")
                .GetProperty("userScope")
                .GetProperty("configuredFiles")
                .GetInt32());

        // An adapter the daemon does not know is a 404 in both directions.
        using var unknownConnect = await http.PostAsync("/api/v1/agents/nope/installation", content: null);
        Assert.Equal(HttpStatusCode.NotFound, unknownConnect.StatusCode);
        using var unknownDisconnect = await http.DeleteAsync("/api/v1/agents/nope/installation");
        Assert.Equal(HttpStatusCode.NotFound, unknownDisconnect.StatusCode);
    }

    [Fact]
    public async Task A_project_route_answers_by_id_and_by_its_readable_handle()
    {
        using var http = CreateClient();
        using var projects = JsonDocument.Parse(
            await http.GetStringAsync("api/v1/projects", CancellationToken.None));
        var project = projects.RootElement
            .EnumerateArray()
            .Single(item => string.Equals(
                item.GetProperty("id").GetString(),
                fixture.ProjectId,
                StringComparison.Ordinal));
        var handle = project.GetProperty("slug").GetString();
        Assert.False(string.IsNullOrWhiteSpace(handle));
        Assert.NotEqual(fixture.ProjectId, handle);

        // The UI stopped handing out id-addressed links, and the API keeps accepting them: the id is the key
        // every stored card, relation and execution carries, so a route that dropped it would strand them.
        using var byId = await http.GetAsync(
            $"api/v1/projects/{fixture.ProjectId}/board",
            CancellationToken.None);
        using var byHandle = await http.GetAsync(
            $"api/v1/projects/{handle}/board",
            CancellationToken.None);
        byId.EnsureSuccessStatusCode();
        byHandle.EnsureSuccessStatusCode();

        using var idDocument = JsonDocument.Parse(
            await byId.Content.ReadAsStringAsync(CancellationToken.None));
        using var handleDocument = JsonDocument.Parse(
            await byHandle.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal(
            idDocument.RootElement.GetProperty("project").GetProperty("id").GetString(),
            handleDocument.RootElement.GetProperty("project").GetProperty("id").GetString());
        Assert.Equal(
            idDocument.RootElement.GetProperty("cards").GetArrayLength(),
            handleDocument.RootElement.GetProperty("cards").GetArrayLength());
    }

    [Fact]
    public async Task The_execution_life_cycle_runs_over_http()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var created = await http.PostAsJsonAsync("/api/v1/projects/initialize", new { rootPath = root });
            created.EnsureSuccessStatusCode();
            var project = await created.Content.ReadFromJsonAsync<JsonElement>();
            var projectId = project.GetProperty("id").GetString();

            var cardResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/cards",
                new { kind = "Task", title = "Life cycle", ownPriority = 0 });
            cardResponse.EnsureSuccessStatusCode();
            var card = await cardResponse.Content.ReadFromJsonAsync<JsonElement>();
            var cardId = card.GetProperty("reference").GetProperty("cardId").GetString();

            // Starting the stage the card sits in. The card enters its pipeline in `backlog`, so that is the
            // stage the interface may start - the same one the agent's tool starts.
            var startedResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/cards/{cardId}/executions",
                new { stageId = "backlog", agentAdapterId = "cline" });
            startedResponse.EnsureSuccessStatusCode();
            var started = await startedResponse.Content.ReadFromJsonAsync<JsonElement>();
            var executionId = started.GetProperty("id").GetString();
            Assert.False(string.IsNullOrWhiteSpace(executionId));
            Assert.Equal("Running", started.GetProperty("state").GetString());
            Assert.Equal("backlog", started.GetProperty("stageId").GetString());

            // A second, different stage of the same card is refused: one unfinished stage is what a card can
            // have, and the interface must not become the way around that rule.
            var secondResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/cards/{cardId}/executions",
                new { stageId = "analysis", agentAdapterId = "cline" });
            Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);

            // Pause, then resume, then the waiting-for-user path of a scope request.
            var pausedResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/executions/{executionId}/pause",
                new { reason = "Waiting for a decision." });
            pausedResponse.EnsureSuccessStatusCode();
            var paused = await pausedResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Paused", paused.GetProperty("state").GetString());

            var resumedResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/executions/{executionId}/resume",
                new { agentAdapterId = "codex" });
            resumedResponse.EnsureSuccessStatusCode();
            var resumed = await resumedResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Running", resumed.GetProperty("state").GetString());

            var scopeResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/executions/{executionId}/scope-expansion",
                new { requestedScopeFiles = new[] { "src/outside.cs" }, reason = "The fix lives outside the scope." });
            scopeResponse.EnsureSuccessStatusCode();
            var waiting = await scopeResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("WaitingForUser", waiting.GetProperty("state").GetString());

            // Answering the request: a refused expansion cannot be worked, so the run is cancelled rather than
            // left waiting for somebody who has already answered.
            var refusedResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/executions/{executionId}/scope-response",
                new { approved = false });
            refusedResponse.EnsureSuccessStatusCode();
            var cancelled = await refusedResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Cancelled", cancelled.GetProperty("state").GetString());

            // An unknown execution is a 404, not a failure: the interface asks about a run that may be gone.
            var missingResponse = await http.PostAsJsonAsync(
                $"/api/v1/projects/{projectId}/executions/no-such-run/pause",
                new { reason = "Nothing to pause." });
            Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// The command queue end to end over HTTP: a screen places a command, an agent takes it and closes it,
    /// and the queue reports each step. This is the channel that lets a request made in the UI reach an agent
    /// that is not running yet.
    /// </summary>
    [Fact]
    public async Task A_command_placed_over_http_is_taken_and_closed_by_an_agent()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;
        const string cardId = "REST-CMD-CARD";

        using var created = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
        {
            cardId,
            kind = "Task",
            title = "Card for the command queue",
            workflowId = "task",
            stageId = "backlog",
            ownPriority = 1
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // Placing a command the agent could not carry out is refused before anything is queued.
        using var incomplete = await http.PostAsJsonAsync($"api/v1/projects/{project}/commands", new
        {
            cardId,
            action = "Start"
        });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

        using var placed = await http.PostAsJsonAsync($"api/v1/projects/{project}/commands", new
        {
            cardId,
            action = "Start",
            stageId = "backlog",
            agentAdapterId = "cline"
        });
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var command = await placed.Content.ReadFromJsonAsync<JsonElement>();
        var commandId = command.GetProperty("id").GetString();
        Assert.Equal("Queued", command.GetProperty("state").GetString());

        // The open queue carries it; the state filter narrows to one state.
        var open = await http.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{project}/commands");
        Assert.Contains(
            open.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == commandId);
        var queued = await http.GetFromJsonAsync<JsonElement>(
            $"/api/v1/projects/{project}/commands?state=queued");
        Assert.Contains(
            queued.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == commandId);

        using var claimed = await http.PostAsJsonAsync(
            $"/api/v1/projects/{project}/commands/{commandId}/claim",
            new { agentAdapterId = "cline" });
        claimed.EnsureSuccessStatusCode();
        Assert.Equal(
            "Taken",
            (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());

        // A second agent cannot take what the first already holds.
        using var stolen = await http.PostAsJsonAsync(
            $"/api/v1/projects/{project}/commands/{commandId}/claim",
            new { agentAdapterId = "codex" });
        Assert.Equal(HttpStatusCode.Conflict, stolen.StatusCode);

        using var finished = await http.PostAsJsonAsync(
            $"/api/v1/projects/{project}/commands/{commandId}/complete",
            new { message = "Stage started." });
        finished.EnsureSuccessStatusCode();
        var closed = await finished.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", closed.GetProperty("state").GetString());
        Assert.Equal("Stage started.", closed.GetProperty("message").GetString());

        // A closed command leaves the open queue but not the history.
        var afterClose = await http.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{project}/commands");
        Assert.DoesNotContain(
            afterClose.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == commandId);
        var all = await http.GetFromJsonAsync<JsonElement>(
            $"/api/v1/projects/{project}/commands?state=all");
        Assert.Contains(
            all.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == commandId);

        // An unknown command is a 404, the same as an unknown run.
        using var missing = await http.PostAsJsonAsync(
            $"/api/v1/projects/{project}/commands/CMD-404/claim",
            new { agentAdapterId = "cline" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>
    /// The board button's request over HTTP: one command that names no card, taken once, closed with the
    /// reason the pass stopped - or with the summary it finished on.
    /// </summary>
    [Fact]
    public async Task Working_the_board_is_placed_without_a_card_and_carries_its_outcome()
    {
        using var http = CreateClient();
        var project = fixture.ProjectId;

        using var placed = await http.PostAsJsonAsync($"api/v1/projects/{project}/commands", new
        {
            action = "RunBoard",
            requestedBy = "the board"
        });
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var command = await placed.Content.ReadFromJsonAsync<JsonElement>();
        var commandId = command.GetProperty("id").GetString();
        Assert.Equal("RunBoard", command.GetProperty("action").GetString());
        Assert.Equal(JsonValueKind.Null, command.GetProperty("cardId").ValueKind);

        // One project works its board once: the second press is refused with the daemon's own words.
        using var second = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/commands",
            new { action = "RunBoard" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        // A pass that named a card is a request the action cannot honour, so it is refused rather than
        // stored with a field nobody would read.
        using var withCard = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/commands",
            new { cardId = "REST-CMD-CARD", action = "RunBoard" });
        Assert.Equal(HttpStatusCode.BadRequest, withCard.StatusCode);

        using var claimed = await http.PostAsJsonAsync(
            $"/api/v1/projects/{project}/commands/{commandId}/claim",
            new { agentAdapterId = "cline" });
        claimed.EnsureSuccessStatusCode();

        // Where the pass stopped is what the board shows, so the reason travels in the command's message.
        using var failed = await http.PostAsJsonAsync(
            $"/api/v1/projects/{project}/commands/{commandId}/fail",
            new { message = "Stopped on the agent's rate limit." });
        failed.EnsureSuccessStatusCode();
        var closed = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Failed", closed.GetProperty("state").GetString());
        Assert.Equal("Stopped on the agent's rate limit.", closed.GetProperty("message").GetString());

        // Closed, so the button works again.
        using var again = await http.PostAsJsonAsync(
            $"api/v1/projects/{project}/commands",
            new { action = "RunBoard" });
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task Project_memory_is_listed_searched_read_written_and_removed_over_http()
    {
        using var http = CreateClient();
        var projects = await http.GetFromJsonAsync<JsonElement>("api/v1/projects");
        var handle = projects.EnumerateArray()
            .First(project => project.GetProperty("id").GetString() == fixture.ProjectId)
            .GetProperty("handle").GetString()!;
        var path = $"rest-{Guid.NewGuid():N}/decision.md";

        // Written under the readable handle, found under the id: memory belongs to the project, whatever the
        // address a screen used to reach it.
        using var stored = await http.PutAsJsonAsync(
            $"api/v1/projects/{handle}/memory/document",
            new { path, content = "# Decision\n\nWe keep zebrafish tables sorted." });
        stored.EnsureSuccessStatusCode();

        var list = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{fixture.ProjectId}/memory");
        Assert.Contains(list.EnumerateArray(), entry => entry.GetProperty("path").GetString() == path);

        var found = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{fixture.ProjectId}/memory/search?q=zebrafish");
        Assert.Contains(found.EnumerateArray(), entry => entry.GetProperty("path").GetString() == path);

        var read = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{handle}/memory/document?path={Uri.EscapeDataString(path)}");
        Assert.Contains("zebrafish", read.GetProperty("content").GetString(), StringComparison.Ordinal);

        // A path that leaves the memory directory, or is not Markdown, is refused with its reason.
        using var escape = await http.PutAsJsonAsync(
            $"api/v1/projects/{handle}/memory/document",
            new { path = "../outside.md", content = "no" });
        Assert.Equal(HttpStatusCode.BadRequest, escape.StatusCode);
        using var notMarkdown = await http.GetAsync(
            $"api/v1/projects/{handle}/memory/document?path=notes.txt");
        Assert.Equal(HttpStatusCode.BadRequest, notMarkdown.StatusCode);

        // An unknown project and a missing document are both 404, and say which.
        using var noProject = await http.GetAsync("api/v1/projects/no-such-project/memory");
        Assert.Equal(HttpStatusCode.NotFound, noProject.StatusCode);
        using var removed = await http.DeleteAsync(
            $"api/v1/projects/{handle}/memory/document?path={Uri.EscapeDataString(path)}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var gone = await http.GetAsync(
            $"api/v1/projects/{handle}/memory/document?path={Uri.EscapeDataString(path)}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        var after = await http.GetFromJsonAsync<JsonElement>(
            $"api/v1/projects/{fixture.ProjectId}/memory/search?q=zebrafish");
        Assert.DoesNotContain(after.EnumerateArray(), entry => entry.GetProperty("path").GetString() == path);
    }

    [Fact]
    public async Task Sending_the_finished_cards_to_the_archive_is_one_request_that_says_what_it_did()
    {
        using var http = CreateClient();
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // A project of its own: the action archives every finished card of the project, so sharing the
            // fixture's project would take cards other specs are still working with.
            var created = await http.PostAsJsonAsync("/api/v1/projects/initialize", new { rootPath = root });
            created.EnsureSuccessStatusCode();
            var project = (await created.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("id")
                .GetString()!;

            // Three cards, three states: one that finished its pipeline, one standing in the done column with its
            // closing run still open, one still in work.
            var finished = CardId("FIN");
            var open = CardId("OPEN");
            var working = CardId("WORK");
            foreach (var cardId in new[] { finished, open, working })
            {
                using var card = await http.PostAsJsonAsync($"api/v1/projects/{project}/cards", new
                {
                    cardId,
                    kind = "Task",
                    title = cardId,
                    workflowId = "task",
                    stageId = "backlog",
                    ownPriority = 1
                });
                Assert.Equal(HttpStatusCode.Created, card.StatusCode);
            }

            await WalkToDoneAsync(http, project, finished);
            await WalkToDoneAsync(http, project, working);

            // The same action narrowed to the cards named: the release page asks exactly this way, so the two
            // screens share one rule rather than stating it twice.
            using var narrowed = await http.PostAsJsonAsync(
                $"api/v1/projects/{project}/cards/archive-finished",
                new { cardIds = new[] { working } });
            narrowed.EnsureSuccessStatusCode();
            var narrowedResult = await narrowed.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal([working], Ids(narrowedResult, "archived"));
            Assert.Empty(Ids(narrowedResult, "refused"));

            // The card whose closing run is left open goes last: a project allows one running stage at a time, so
            // leaving this one hanging is the last thing the walk can do.
            await WalkToDoneAsync(http, project, open, completeLast: false);

            // No body at all: the request is the button's own question - "archive the finished ones" - and the
            // daemon answers it rather than being handed the list the screen guessed at.
            using var archived = await http.PostAsync(
                $"api/v1/projects/{project}/cards/archive-finished", content: null);
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
            var result = await archived.Content.ReadFromJsonAsync<JsonElement>();
            var taken = Ids(result, "archived");
            Assert.Contains(finished, taken);
            Assert.DoesNotContain(open, taken);
            Assert.DoesNotContain(working, taken);

            // The card whose closing run was never finished stays on the board, and the answer names it with the
            // gate's own reason instead of reporting a success the board contradicts.
            Assert.Equal([open], Ids(result, "refused"));
            Assert.Contains(
                "open run",
                result.GetProperty("refused")[0].GetProperty("reason").GetString(),
                StringComparison.Ordinal);

            // A card still in work is not a refusal: it is not what the request asked about, and answering with
            // the whole board would be an answer to a question nobody asked.
            var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/board");
            Assert.Contains(Archived(board), cardId => cardId == finished);
            Assert.Contains(Archived(board), cardId => cardId == working);
            Assert.Contains(OnBoard(board), cardId => cardId == open);

            // Pressed again with nothing left to take: a success with zero, not an error, and the same refusal as
            // before - the card has not become archivable by being asked about twice.
            using var again = await http.PostAsync(
                $"api/v1/projects/{project}/cards/archive-finished", content: null);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var second = await again.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Empty(Ids(second, "archived"));
            Assert.Equal([open], Ids(second, "refused"));

            // A body the action cannot read is refused out loud rather than treated as "no filter": silently
            // archiving everything because the filter did not parse is the one answer that must never happen.
            using var notJson = await http.PostAsync(
                $"api/v1/projects/{project}/cards/archive-finished",
                new StringContent("cardIds=FIN-1", System.Text.Encoding.UTF8, "text/plain"));
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, notJson.StatusCode);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>A card id that is unique per run and short enough to stay readable in a failure message.</summary>
    private static string CardId(string stem) => $"{stem}-{Guid.NewGuid():N}"[..12];

    /// <summary>One of the two id lists of the archive answer, read as plain strings.</summary>
    private static string[] Ids(JsonElement result, string property) =>
        result.GetProperty(property)
            .EnumerateArray()
            .Select(item => property == "archived"
                ? item.GetString()!
                : item.GetProperty("cardId").GetString()!)
            .ToArray();

    /// <summary>The ids of the cards the board is drawing, and of the ones it put away.</summary>
    private static string[] OnBoard(JsonElement board) => CardIds(board.GetProperty("cards"));

    private static string[] Archived(JsonElement board) => CardIds(board.GetProperty("archivedCards"));

    private static string[] CardIds(JsonElement cards) =>
        cards.EnumerateArray()
            .Select(card => card.GetProperty("reference").GetProperty("cardId").GetString()!)
            .ToArray();

    /// <summary>
    /// Walks a card to the end of its own pipeline over REST, one stage at a time. The closing stage is left open
    /// when asked, which is how a spec hands the archive gate a card that stands in the done column without having
    /// finished it.
    /// </summary>
    private static async Task WalkToDoneAsync(
        HttpClient http,
        string project,
        string cardId,
        bool completeLast = true)
    {
        foreach (var stage in new[] { "analysis", "implementation", "review", "done" })
        {
            using var started = await http.PostAsJsonAsync(
                $"api/v1/projects/{project}/cards/{cardId}/executions",
                new { stageId = stage, agentAdapterId = "cline" });
            Assert.True(
                started.StatusCode == HttpStatusCode.OK,
                $"{cardId} could not start {stage}: {started.StatusCode} {await started.Content.ReadAsStringAsync()}");

            // A stage closes on an estimate made during its own run, so the walk records one: the readiness
            // criterion is what says the work is finished, and without it the completion is refused. The revision
            // is read from the board because starting the run moved the card.
            var board = await http.GetFromJsonAsync<JsonElement>($"api/v1/projects/{project}/board");
            var revision = board.GetProperty("cards")
                .EnumerateArray()
                .First(card => card.GetProperty("reference").GetProperty("cardId").GetString() == cardId)
                .GetProperty("revision")
                .GetInt64();
            using var estimated = await http.PutAsJsonAsync(
                $"api/v1/projects/{project}/cards/{cardId}",
                new
                {
                    title = cardId,
                    ownPriority = 1,
                    declaredScopeFiles = Array.Empty<string>(),
                    expectedRevision = revision,
                    criterionValues = new Dictionary<string, decimal> { ["readiness"] = 8 }
                });
            Assert.True(
                estimated.StatusCode == HttpStatusCode.OK,
                $"{cardId} could not be estimated in {stage}: {estimated.StatusCode} " +
                $"{await estimated.Content.ReadAsStringAsync()}");

            if (stage == "done" && !completeLast)
            {
                return;
            }

            var executionId = (await started.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("id")
                .GetString();
            using var completed = await http.PostAsJsonAsync(
                $"api/v1/projects/{project}/executions/{executionId}/complete",
                new { actualChangedFiles = Array.Empty<string>(), artifacts = Array.Empty<string>() });
            Assert.True(
                completed.StatusCode == HttpStatusCode.OK,
                $"{cardId} could not complete {stage}: {completed.StatusCode} " +
                $"{await completed.Content.ReadAsStringAsync()}");
        }
    }
}
