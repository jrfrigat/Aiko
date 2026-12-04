using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Cards;
using Aiko.Domain.Execution;
using Aiko.Pwa.Contracts;
using Aiko.Pwa.Resources;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Aiko.Pwa.Services;

/// <summary>
/// The cockpit's shared workspace: the registered projects, the daemon's identity, the open project's
/// board and settings, and the live SSE subscription.
/// </summary>
/// <remarks>
/// The shell used to own all of this, which is why every screen lived in one component. The screens are
/// separate routes now, so the state sits in a scoped service instead: the rail, the card drawer and
/// whichever page is on screen all read the same snapshot, and nothing has to pass a board down the
/// tree. <see cref="Changed"/> is how a background update (an SSE event, a project switch) reaches the
/// page - the data is already here, the subscriber only re-renders.
/// </remarks>
internal sealed class WorkspaceState : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly ProjectEventClient _events;
    private readonly NavigationManager _navigation;
    private readonly IJSRuntime _js;
    private readonly BoardPresence _presence = new();
    private readonly object _sync = new();
    private Task? _initialization;
    private CancellationTokenSource? _boardReloadDelay;
    private DotNetObjectReference<WorkspaceState>? _visibility;
    private bool _shellLoaded;
    private bool _disposed;
    private long _projectGeneration;
    private long _agentConfigsLoadGeneration;

    /// <summary>
    /// Creates the state over the app's HTTP client, the browser's navigation and its JS runtime.
    /// </summary>
    public WorkspaceState(HttpClient http, NavigationManager navigation, IJSRuntime js)
    {
        _http = http;
        _navigation = navigation;
        _js = js;
        _events = new ProjectEventClient(js);
        _events.Received += OnProjectEventAsync;
        _events.ConnectionChanged += OnEventConnectionChangedAsync;
    }

    /// <summary>Registered projects, in the daemon's order.</summary>
    public IReadOnlyList<RegisteredProject> Projects { get; private set; } = [];

    /// <summary>Agent adapters the daemon discovered, with their installations.</summary>
    public IReadOnlyList<AgentAdapterOption> Agents { get; private set; } = [];

    /// <summary>
    /// Which agents the open project has been connected to, as the project's own files report it.
    /// </summary>
    /// <remarks>
    /// Deliberately not part of <see cref="Agents"/>: that list is machine-wide - the agent is installed and
    /// connected for the user - while this one is about the project, and the two answers differ for a project
    /// nobody has connected an agent to yet.
    /// </remarks>
    public IReadOnlyList<AgentProjectConnection> ProjectConnections { get; private set; } = [];

    /// <summary>Effective agent configurations of the open project.</summary>
    public IReadOnlyList<EffectiveAgentConfig> AgentConfigs { get; private set; } = [];

    internal string? AgentConfigsProjectId { get; private set; }
    internal string? AgentConfigsError { get; private set; }
    internal long ProjectGeneration => _projectGeneration;

    /// <summary>
    /// Effective agent configurations of the installation: adapter defaults plus the user-level layer.
    /// </summary>
    /// <remarks>
    /// Kept apart from <see cref="AgentConfigs"/> so opening the installation's agents screen does not
    /// replace the project list a card or the project screen is reading.
    /// </remarks>
    public IReadOnlyList<EffectiveAgentConfig> UserAgentConfigs { get; private set; } = [];

    /// <summary>
    /// The project templates a new project can be created from. Read once with the rest of the shell data;
    /// the only one that exists today is the built-in default.
    /// </summary>
    public IReadOnlyList<ProjectTemplateSummary> Templates { get; private set; } = [];

    /// <summary>The daemon's own identification, when it answered.</summary>
    public SystemInfo? System { get; private set; }

    /// <summary>
    /// Round-trip time of the daemon's identification call, in milliseconds, or null before that call
    /// completes. The design's top bar reports a live round-trip next to the endpoint; this is the
    /// measured value behind it.
    /// </summary>
    public int? DaemonLatencyMs { get; private set; }

    /// <summary>The open project's board, or null when no project is open.</summary>
    public ProjectBoardSnapshot? Board { get; private set; }

    /// <summary>
    /// The open project's command queue: what a screen asked an agent to do, and what came of it.
    /// </summary>
    /// <remarks>
    /// The whole queue rather than its open half, because the card shows both: "waiting" and "taken" are what
    /// a person watches while the request is in flight, and a command the agent closed - with the message it
    /// left - is the answer to the question the button asked. Reading only the open commands hid exactly
    /// that, so a request that failed looked like one that was never placed. The daemon hands out the whole
    /// file on one GET, so the cost is the same either way.
    /// </remarks>
    public IReadOnlyList<CardCommand> Commands { get; private set; } = [];

    /// <summary>The open project's effective settings view, or null when no project is open.</summary>
    public AppSettingsView? SettingsView { get; private set; }

    /// <summary>
    /// What the current route carried for the open project: its readable slug, or its id on a link that
    /// still uses one. Both resolve everywhere - the catalog, the REST routes and the MCP route - so the
    /// value is passed through unchanged rather than translated at every call site.
    /// </summary>
    public string? SelectedProjectId { get; private set; }

    /// <summary>The last failure to show, cleared by the next successful load.</summary>
    public string? Error { get; private set; }

    /// <summary>Whether a load is in flight that the page cannot be shown without: the first one, or a project switch.</summary>
    public bool Loading { get; private set; } = true;

    /// <summary>
    /// Whether a refresh of data the page already shows is in flight. Kept apart from <see cref="Loading"/>
    /// because the shell replaces the page with its spinner while loading, and a refresh must not destroy a
    /// page with unsaved input on it.
    /// </summary>
    public bool Refreshing { get; private set; }

    /// <summary>
    /// Whether the open project's screen is still waiting for the snapshot it is about: a project is open
    /// or still being opened, nothing has been read for it yet, and no failure has been recorded.
    /// </summary>
    /// <remarks>
    /// <see cref="Board"/> being null cannot answer this on its own - it is null both while the first read
    /// is in flight and after that read failed - and a screen owes those two different answers: a skeleton
    /// for the wait, its alert for the failure. <see cref="Loading"/> covers the first load and a project
    /// switch; <c>_shellLoaded</c> covers the first load specifically, because before it the project is not
    /// chosen yet either; and <see cref="SelectedProjectId"/> keeps a screen from flashing the alert in the
    /// moment between the shell arriving and the route's project being taken. A failure is what
    /// <see cref="Error"/> records - and it is cleared at the end of every read that came back, so a
    /// recovered screen goes back to waiting rather than staying on a message that is no longer true.
    /// </remarks>
    public bool BoardPending =>
        IsBoardPending(Loading, _shellLoaded, SelectedProjectId, Board is not null, Error is not null);

    /// <summary>
    /// The rule behind <see cref="BoardPending"/>, over the inputs it reads.
    /// </summary>
    /// <remarks>
    /// A named function rather than an inline expression so the rule can be pinned: the property itself
    /// needs a live client and a project to say anything, while the question it answers is a question
    /// about these five facts.
    /// </remarks>
    internal static bool IsBoardPending(
        bool loading,
        bool shellLoaded,
        string? selectedProjectId,
        bool hasBoard,
        bool hasError) =>
        !hasBoard && !hasError && (loading || !shellLoaded || selectedProjectId is not null);

    /// <summary>Whether the open project's SSE stream is connected, as the browser reported it.</summary>
    public bool EventsConnected { get; private set; }

    /// <summary>
    /// Why the SSE stream is not connected, or null while it is. Shown in the shell so a silent stream
    /// reads as a cause rather than as "the board is stale again".
    /// </summary>
    public string? EventsStatusMessage { get; private set; }

    /// <summary>Bumped on every event whose data the card drawer re-reads: an execution change, a note or an artifact.</summary>
    public int ExecutionPulse { get; private set; }

    /// <summary>Bumped on every release or release-plan change, so an open release screen re-reads its data.</summary>
    public int ReleasePulse { get; private set; }

    /// <summary>Raised for every agent log line received over the project stream.</summary>
    public event Func<ExecutionLogLine, Task>? ExecutionLogReceived;

    /// <summary>Raised whenever the snapshot above changed; subscribers re-render.</summary>
    public event Func<Task>? Changed;

    /// <summary>The open project as registered, or null.</summary>
    public RegisteredProject? SelectedProject => SelectedProjectId is null
        ? null
        : Projects.FirstOrDefault(project =>
            string.Equals(project.Id, SelectedProjectId, StringComparison.Ordinal) ||
            string.Equals(project.Slug, SelectedProjectId, StringComparison.Ordinal));

    /// <summary>The local endpoint the daemon serves, as the top bar's host pill.</summary>
    public string HostCaption => _http.BaseAddress is { } address
        ? $"{address.Host}:{address.Port}"
        : "—";

    /// <summary>
    /// Loads the shell data once - the registered projects, the daemon identity and the agents. Every
    /// other entry point awaits this, so a page can be the first one to ask.
    /// </summary>
    public Task EnsureInitializedAsync() => _initialization ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        await LoadShellAsync();
        Loading = false;
        await SubscribeVisibilityAsync();
        await NotifyAsync();
    }

    /// <summary>
    /// Reads the shell: the registered projects and the daemon's own identity, plus the agent list and the
    /// templates the screens draw from. Returns whether it came back.
    /// </summary>
    /// <remarks>
    /// A failure is recorded in <see cref="Error"/> rather than thrown, because a tab whose first load met a
    /// daemon that was not running has to be able to read the shell again later - see <see cref="CatchUpAsync"/>.
    /// What counts as the shell being here is the project list and the daemon identity: the agent and template
    /// lists stay overview information whose failure turns nothing into an error screen. The empty project list
    /// of an installation without projects is a legitimate answer, which is why the fact is a flag rather than a
    /// count.
    /// </remarks>
    private async Task<bool> LoadShellAsync()
    {
        try
        {
            Projects = await _http.GetFromJsonAsync<IReadOnlyList<RegisteredProject>>(
                "api/v1/projects", PwaJson.Options) ?? [];
            // The top bar's version tag comes from the daemon itself, not from the client build. The
            // stopwatch around the call fills the design's round-trip telemetry with a measured number
            // instead of a mock one.
            var roundTrip = Stopwatch.StartNew();
            System = await _http.GetFromJsonAsync<SystemInfo>("api/v1/system", PwaJson.Options);
            roundTrip.Stop();
            DaemonLatencyMs = (int)roundTrip.ElapsedMilliseconds;
            // The bundle version this tab was loaded with, kept so a later probe can tell that the daemon now
            // serves a different one: the client is then older than the daemon and says so.
            _loadedAssetsVersion ??= System?.AssetsVersion;
            // Which agents the daemon can see is overview information: a failure here must not turn
            // the board into an error screen.
            try
            {
                Agents = await _http.GetFromJsonAsync<IReadOnlyList<AgentAdapterOption>>(
                    "api/v1/agents", PwaJson.Options) ?? [];
            }
            catch (Exception)
            {
                Agents = [];
            }

            // The templates a project can be created from. Same reasoning: the dashboard is still usable
            // without them, and an install that never created a project has no templates root yet.
            await ReloadTemplatesAsync();
        }
        catch (Exception exception)
        {
            Error = FailureText.Describe(exception);
            return false;
        }

        _shellLoaded = true;
        // The shell is here, so a message about it not being here is no longer true.
        Error = null;
        return true;
    }

    /// <summary>
    /// Opens a project, as addressed by the route. The board is re-read only when the project actually
    /// changed, so moving between its pages keeps the snapshot and the live subscription.
    /// </summary>
    /// <remarks>
    /// A route that names the project by its immutable id is entered again on the handle address, and the
    /// navigation replaces the entry so the back button never returns to an address the UI itself never
    /// builds. The id stays valid for the REST and MCP routes - it is the key every stored file carries -
    /// but it is not an address a person should end up reading.
    /// </remarks>
    public async Task EnsureProjectAsync(string projectId)
    {
        await EnsureInitializedAsync();
        if (ProjectRoutes.ReadableHandle(Projects, projectId) is { } handle &&
            ProjectRoutes.WithHandle(_navigation.Uri, projectId, handle) is { } target)
        {
            _navigation.NavigateTo(target, replace: true);
            return;
        }

        if (string.Equals(SelectedProjectId, projectId, StringComparison.Ordinal))
        {
            return;
        }

        SelectedProjectId = projectId;
        Board = null;
        SettingsView = null;
        var generation = ResetProjectAgentConfigs();
        // The connections belong to the project that was open: left in place they were drawn as the new
        // project's until the read below came back, which is the other half of the settings screen's flicker
        // (TASK-334). The board and the effective settings are cleared for the same reason.
        ProjectConnections = [];
        Loading = true;
        await NotifyAsync();
        try
        {
            await LoadBoardAsync();
            if (generation == _projectGeneration)
            {
                await LoadProjectConnectionsAsync();
                await ConnectEventsAsync();
            }
        }
        finally
        {
            if (generation == _projectGeneration)
            {
                Loading = false;
                await NotifyAsync();
            }
        }
    }

    /// <summary>
    /// Leaves the open project and returns to the global view: the dashboard has no board, so the
    /// snapshot and the live subscription are released.
    /// </summary>
    public async Task ClearProjectAsync()
    {
        await EnsureInitializedAsync();
        if (SelectedProjectId is null)
        {
            return;
        }

        SelectedProjectId = null;
        Board = null;
        SettingsView = null;
        ResetProjectAgentConfigs();
        ProjectConnections = [];
        Loading = false;
        await _events.CloseAsync();
        EventsConnected = false;
        EventsStatusMessage = null;
        await NotifyAsync();
    }

    /// <summary>
    /// Re-reads the open project's board and effective settings. Does not toggle <see cref="Loading"/>:
    /// callers that want the shell's spinner use <see cref="ReloadAsync"/>.
    /// </summary>
    public async Task LoadBoardAsync()
    {
        // Taken before the read starts: whether this attempt still speaks for the tab is decided when it ends,
        // not when it begins.
        var epoch = _presence.Epoch;
        var generation = _projectGeneration;
        if (SelectedProjectId is null)
        {
            // Nothing is read here, so nothing is cleared either: the plate going away is the reward of a read
            // that came back, not of one that never happened - which is how a tab whose shell never loaded lost
            // its message and kept its empty screen.
            Board = null;
            Commands = [];
            await NotifyAsync();
            return;
        }

        try
        {
            var projectId = Uri.EscapeDataString(SelectedProjectId);
            var board = await _http.GetFromJsonAsync<ProjectBoardSnapshot>(
                $"api/v1/projects/{projectId}/board", PwaJson.Options);
            if (generation != _projectGeneration)
            {
                return;
            }

            Board = board;
            var settings = await _http.GetFromJsonAsync<AppSettingsView>(
                $"api/v1/projects/{projectId}/settings", PwaJson.Options);
            if (generation != _projectGeneration)
            {
                return;
            }

            SettingsView = settings;
            await ReloadCommandsAsync(projectId);
            // The board is here, so a message saying it is not is no longer true. Cleared on the success of the
            // read rather than at its start: an attempt that fails must not take the plate away on its way in.
            Error = null;
        }
        catch (Exception exception)
        {
            // A read that was in flight while the tab was away says nothing about the board the person is
            // looking at now: its failure is dropped, and the read the return schedules is the one that gets to
            // speak. A read made while the tab is on screen is reported as it always was.
            if (generation != _projectGeneration)
            {
                return;
            }

            if (_presence.IsCurrent(epoch))
            {
                Error = FailureText.Describe(exception);
            }
        }

        await NotifyAsync();
    }

    /// <summary>
    /// Places a command for an agent and refreshes the queue so the screen shows it waiting.
    /// </summary>
    /// <remarks>
    /// The daemon records the command and answers immediately; nothing is started here, because Aiko does
    /// not run agent processes. What the person sees afterwards is the queue's own state, which is why this
    /// re-reads it rather than remembering anything locally.
    /// </remarks>
    /// <param name="projectId">The project the command belongs to; the caller knows it.</param>
    /// <param name="request">Which card, which action, and what the action needs.</param>
    /// <returns>The placed command, or null when the daemon refused it.</returns>
    public async Task<CardCommand?> PlaceCommandAsync(string projectId, PlaceCommandRequest request)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return null;
        }

        Error = null;
        try
        {
            var route = Uri.EscapeDataString(projectId);
            using var response = await _http.PostAsJsonAsync(
                $"api/v1/projects/{route}/commands",
                request,
                PwaJson.Options);
            if (!response.IsSuccessStatusCode)
            {
                // The daemon's own words say which rule refused it - a card that is not there, or an action
                // missing what it needs - and that is what the person can act on.
                var refusal = await response.Content.ReadFromJsonAsync<ErrorResponse>(
                    PwaJson.Options);
                Error = refusal?.Message ?? FailureText.Describe(
                    new HttpRequestException(response.ReasonPhrase));
                await NotifyAsync();
                return null;
            }

            var command = await response.Content.ReadFromJsonAsync<CardCommand>(PwaJson.Options);
            await ReloadCommandsAsync(route);
            await NotifyAsync();
            return command;
        }
        catch (Exception exception)
        {
            Error = FailureText.Describe(exception);
            await NotifyAsync();
            return null;
        }
    }

    /// <summary>
    /// Reads the effective agent configurations of a project, so the settings screen can offer a transport.
    /// </summary>
    public async Task LoadAgentConfigsAsync(string projectId)
    {
        if (!IsActiveProject(projectId))
        {
            return;
        }

        var projectGeneration = _projectGeneration;
        var loadGeneration = ++_agentConfigsLoadGeneration;
        IReadOnlyList<EffectiveAgentConfig> configs = [];
        string? error = null;
        try
        {
            configs = await _http.GetFromJsonAsync<IReadOnlyList<EffectiveAgentConfig>>(
                $"api/v1/projects/{Uri.EscapeDataString(projectId)}/agent-configs",
                PwaJson.Options) ?? [];
        }
        catch (Exception exception)
        {
            error = FailureText.Describe(exception);
        }

        if (projectGeneration != _projectGeneration || loadGeneration != _agentConfigsLoadGeneration)
        {
            return;
        }

        AgentConfigs = configs;
        AgentConfigsProjectId = projectId;
        AgentConfigsError = error;
        if (error is not null)
        {
            Error = error;
        }

        await NotifyAsync();
    }

    /// <summary>
    /// Saves the project layer of one agent configuration and keeps the effective answer it returns.
    /// </summary>
    public async Task<bool> SaveAgentConfigAsync(string projectId, AgentConfig config)
    {
        if (!IsActiveProject(projectId) || string.IsNullOrWhiteSpace(config.Id))
        {
            return false;
        }

        var generation = _projectGeneration;
        Error = null;
        try
        {
            using var response = await _http.PutAsJsonAsync(
                $"api/v1/projects/{Uri.EscapeDataString(projectId)}/agent-configs/{Uri.EscapeDataString(config.Id)}",
                config,
                PwaJson.Options);
            if (!response.IsSuccessStatusCode)
            {
                var refusal = await response.Content.ReadFromJsonAsync<ErrorResponse>(
                    PwaJson.Options);
                if (generation != _projectGeneration)
                {
                    return false;
                }

                Error = refusal?.Message ?? FailureText.Describe(
                    new HttpRequestException(response.ReasonPhrase));
                await NotifyAsync();
                return false;
            }

            var effective = await response.Content.ReadFromJsonAsync<EffectiveAgentConfig>(
                PwaJson.Options);
            if (generation != _projectGeneration)
            {
                return true;
            }

            if (effective is not null)
            {
                AgentConfigs = AgentConfigs
                    .Select(item => StringComparer.Ordinal.Equals(item.Id, effective.Id)
                        ? effective
                        : item)
                    .ToArray();
            }

            await NotifyAsync();
            return true;
        }
        catch (Exception exception)
        {
            if (generation == _projectGeneration)
            {
                Error = FailureText.Describe(exception);
                await NotifyAsync();
            }

            return false;
        }
    }

    private bool IsActiveProject(string projectId) =>
        string.Equals(Board?.Project.Id, projectId, StringComparison.Ordinal);

    private long ResetProjectAgentConfigs()
    {
        AgentConfigs = [];
        AgentConfigsProjectId = null;
        AgentConfigsError = null;
        return ++_projectGeneration;
    }

    /// <summary>Reads the installation-level effective agent configurations.</summary>
    public async Task LoadUserAgentConfigsAsync()
    {
        try
        {
            UserAgentConfigs = await _http.GetFromJsonAsync<IReadOnlyList<EffectiveAgentConfig>>(
                "api/v1/agent-configs",
                PwaJson.Options) ?? [];
        }
        catch (Exception exception)
        {
            Error = FailureText.Describe(exception);
            UserAgentConfigs = [];
        }

        await NotifyAsync();
    }

    /// <summary>
    /// Checks whether the Claude Code CLI the native launch uses is installed. A probe that cannot run is
    /// null rather than an error: the settings screen must stay usable, and the launch itself will speak.
    /// </summary>
    public async Task<AgentLaunchProbe?> ProbeClaudeCodeAsync()
    {
        try
        {
            return await _http.GetFromJsonAsync<AgentLaunchProbe>(
                "api/v1/agents/claude-code/launch-probe",
                PwaJson.Options);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Saves the user layer of one agent configuration and keeps the effective answer.</summary>
    public async Task<bool> SaveUserAgentConfigAsync(AgentConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Id))
        {
            return false;
        }

        Error = null;
        try
        {
            using var response = await _http.PutAsJsonAsync(
                $"api/v1/agent-configs/{Uri.EscapeDataString(config.Id)}",
                config,
                PwaJson.Options);
            if (!response.IsSuccessStatusCode)
            {
                var refusal = await response.Content.ReadFromJsonAsync<ErrorResponse>(
                    PwaJson.Options);
                Error = refusal?.Message ?? FailureText.Describe(
                    new HttpRequestException(response.ReasonPhrase));
                await NotifyAsync();
                return false;
            }

            var effective = await response.Content.ReadFromJsonAsync<EffectiveAgentConfig>(
                PwaJson.Options);
            if (effective is not null)
            {
                UserAgentConfigs = UserAgentConfigs
                    .Where(item => !StringComparer.Ordinal.Equals(item.Id, effective.Id))
                    .Append(effective)
                    .OrderBy(item => item.AdapterId ?? item.Id, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            await NotifyAsync();
            return true;
        }
        catch (Exception exception)
        {
            Error = FailureText.Describe(exception);
            await NotifyAsync();
            return false;
        }
    }

    /// <summary>Removes the user layer of one instance; the adapter default or project layer remains.</summary>
    public async Task<bool> DeleteUserAgentConfigAsync(string instanceId)
    {
        var removed = await DeleteAgentConfigAsync(
            $"api/v1/agent-configs/{Uri.EscapeDataString(instanceId)}");
        if (removed)
        {
            await LoadUserAgentConfigsAsync();
        }

        return removed;
    }

    /// <summary>Removes a project override, returning the instance to its installation configuration.</summary>
    public async Task<bool> DeleteProjectAgentConfigAsync(string projectId, string instanceId)
    {
        if (!IsActiveProject(projectId))
        {
            return false;
        }

        var generation = _projectGeneration;
        var removed = await DeleteAgentConfigAsync(
            $"api/v1/projects/{Uri.EscapeDataString(projectId)}/agent-configs/" +
            $"{Uri.EscapeDataString(instanceId)}", generation);
        if (removed && generation == _projectGeneration)
        {
            await LoadAgentConfigsAsync(projectId);
        }

        return removed;
    }

    /// <summary>
    /// Deletes one stored agent-configuration layer. A layer that is already absent counts as done: the
    /// caller asked for inheritance, and there is nothing left to remove twice.
    /// </summary>
    private async Task<bool> DeleteAgentConfigAsync(string url, long? projectGeneration = null)
    {
        Error = null;
        string? failure = null;
        try
        {
            using var response = await _http.DeleteAsync(url);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            {
                var refusal = await response.Content.ReadFromJsonAsync<ErrorResponse>(
                    PwaJson.Options);
                failure = refusal?.Message ?? FailureText.Describe(
                    new HttpRequestException(response.ReasonPhrase));
            }
        }
        catch (Exception exception)
        {
            failure = FailureText.Describe(exception);
        }

        if (projectGeneration is null || projectGeneration == _projectGeneration)
        {
            Error = failure;
            await NotifyAsync();
        }

        return failure is null;
    }

    /// <summary>
    /// Asks the daemon where a command would go, so the card can say it before the command is placed.
    /// </summary>
    public async Task<AgentRoute?> ResolveAgentRouteAsync(
        string projectId,
        AgentCommandRequest request)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"api/v1/projects/{Uri.EscapeDataString(projectId)}/agent-route",
                request,
                PwaJson.Options);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<AgentRoute>(PwaJson.Options)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Re-reads the open project's whole command queue. A failure leaves it empty instead of stopping the
    /// screen: the queue is one panel of a page, and an unreadable one must not take the board with it.
    /// </summary>
    /// <param name="escapedProjectId">Project id already escaped for a route.</param>
    private async Task ReloadCommandsAsync(string escapedProjectId)
    {
        try
        {
            Commands = await _http.GetFromJsonAsync<IReadOnlyList<CardCommand>>(
                $"api/v1/projects/{escapedProjectId}/commands?state=all",
                PwaJson.Options) ?? [];
        }
        catch (Exception)
        {
            Commands = [];
        }
    }

    /// <summary>
    /// Re-reads the shell and the open board while the page stays on screen; see <see cref="Refreshing"/>.
    /// </summary>
    public async Task ReloadAsync()
    {
        Refreshing = true;
        await NotifyAsync();
        try
        {
            await ReloadProjectsAsync();
            await ReloadAgentsAsync();

            await LoadBoardAsync();
        }
        finally
        {
            Refreshing = false;
            await NotifyAsync();
        }
    }

    /// <summary>
    /// Registers a project from a path, reloads the project list and opens the new project.
    /// </summary>
    /// <returns>The registered project, or null when the daemon rejected it.</returns>
    public async Task<RegisteredProject?> InitializeProjectAsync(
        string rootPath,
        string? name,
        ProjectGitPolicy gitPolicy,
        string? templateId = null,
        string? slug = null,
        IReadOnlyList<string>? agentAdapterIds = null)
    {
        await EnsureInitializedAsync();
        Error = null;
        try
        {
            using var response = await _http.PostAsJsonAsync(
                "api/v1/projects/initialize",
                new InitializeProjectRequest(rootPath, name, gitPolicy, templateId, slug),
                PwaJson.Options);
            if (!response.IsSuccessStatusCode)
            {
                // A project id that is already taken comes back as a conflict carrying its own sentence.
                // Replacing it with the status code would hide the one thing the user has to change.
                var error = await response.Content.ReadFromJsonAsync<ErrorResponse>(PwaJson.Options);
                Error = error?.Message ?? Loc.Format("ServerRejectedChanges", (int)response.StatusCode);
                return null;
            }

            var project = await response.Content.ReadFromJsonAsync<RegisteredProject>(PwaJson.Options);
            await ReloadProjectsAsync();
            // The first project writes the installation's default template, so the list the add-project
            // form offers is refreshed here rather than at the next page load.
            await ReloadTemplatesAsync();
            if (project is not null && agentAdapterIds is { Count: > 0 })
            {
                // The form asked for these agents, so they are connected in the same gesture: the project is
                // created and connected rather than created and then needing a second step the user must know.
                await ConnectProjectAgentsAsync(project.Id, agentAdapterIds);
            }

            return project;
        }
        catch (Exception exception)
        {
            Error = Loc.Format("AddProjectFailed", FailureText.Describe(exception));
            await NotifyAsync();
            return null;
        }
    }
    /// <summary>
    /// Re-reads the project templates. A failure is not an error state: an installation that never created
    /// a project has no templates root yet, and the daemon writes the default template at the first init.
    /// </summary>
    public async Task ReloadTemplatesAsync()
    {
        try
        {
            Templates = await _http.GetFromJsonAsync<IReadOnlyList<ProjectTemplateSummary>>(
                "api/v1/templates", PwaJson.Options) ?? [];
        }
        catch (Exception)
        {
            Templates = [];
        }
    }

    /// <summary>
    /// Re-reads the agent adapters: whether each agent is installed on this machine and whether Aiko has
    /// connected to it.
    /// </summary>
    /// <summary>
    /// Connects the chosen agents to a project.
    /// </summary>
    /// <remarks>
    /// The same call the CLI makes, and idempotent on the daemon side: an agent that is already connected has
    /// its files rewritten to the same content rather than being reported as a failure, so a user can tick an
    /// agent without first having to know whether it was connected already.
    /// </remarks>
    /// <param name="projectId">Identifier of the project, by id or by handle.</param>
    /// <param name="adapterIds">Adapter ids to connect.</param>
    public async Task ConnectProjectAgentsAsync(string projectId, IReadOnlyList<string> adapterIds)
    {
        if (adapterIds.Count == 0)
        {
            return;
        }

        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"api/v1/projects/{Uri.EscapeDataString(projectId)}/installation",
                new ConnectProjectAgentsRequest(adapterIds),
                PwaJson.Options);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception exception)
        {
            Error = Loc.Format("AddProjectFailed", FailureText.Describe(exception));
            await NotifyAsync();
        }
    }

    /// <summary>
    /// Reads which agents are connected to the open project.
    /// </summary>
    /// <remarks>
    /// A call of its own rather than part of the board: the project's files decide the answer, and they change
    /// when an agent is connected or a file is deleted by hand, not when a card moves. Like the agent list,
    /// this is overview information, so a failure leaves an empty list instead of an error screen.
    /// </remarks>
    public async Task LoadProjectConnectionsAsync()
    {
        if (SelectedProjectId is not { Length: > 0 } projectId)
        {
            ProjectConnections = [];
            return;
        }

        try
        {
            ProjectConnections = await _http.GetFromJsonAsync<IReadOnlyList<AgentProjectConnection>>(
                $"api/v1/projects/{Uri.EscapeDataString(projectId)}/installation",
                PwaJson.Options) ?? [];
        }
        catch (Exception)
        {
            ProjectConnections = [];
        }
    }

    public async Task ReloadAgentsAsync()
    {
        try
        {
            Agents = await _http.GetFromJsonAsync<IReadOnlyList<AgentAdapterOption>>(
                "api/v1/agents", PwaJson.Options) ?? [];
        }
        catch (Exception exception)
        {
            Error = FailureText.Describe(exception);
        }

        await NotifyAsync();
    }



    /// <summary>Re-reads the registered project list.</summary>
    public async Task ReloadProjectsAsync()
    {
        try
        {
            Projects = await _http.GetFromJsonAsync<IReadOnlyList<RegisteredProject>>(
                "api/v1/projects", PwaJson.Options) ?? [];
        }
        catch (Exception exception)
        {
            Error = FailureText.Describe(exception);
        }

        await NotifyAsync();
    }

    /// <summary>
    /// Connects Aiko to one agent on this machine: writes its global <c>/aiko-*</c> skills and commands,
    /// then applies the state the daemon reports back so the card cannot show something older than the
    /// click that was just made.
    /// </summary>
    public Task<bool> ConnectAgentAsync(string adapterId) =>
        SendAgentCommandAsync(HttpMethod.Post, adapterId);

    /// <summary>Removes Aiko's global configuration for one agent, leaving the agent itself alone.</summary>
    public Task<bool> DisconnectAgentAsync(string adapterId) =>
        SendAgentCommandAsync(HttpMethod.Delete, adapterId);

    private async Task<bool> SendAgentCommandAsync(HttpMethod method, string adapterId)
    {
        try
        {
            using var request = new HttpRequestMessage(
                method,
                $"api/v1/agents/{Uri.EscapeDataString(adapterId)}/installation");
            using var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                Error = Loc.Format("AgentConnectFailed", adapterId, (int)response.StatusCode);
                await NotifyAsync();
                return false;
            }

            if (await response.Content.ReadFromJsonAsync<AgentConnectionResponse>(PwaJson.Options) is { } answer)
            {
                Agents = Agents
                    .Select(adapter => StringComparer.Ordinal.Equals(adapter.Id, adapterId)
                        ? answer.Adapter
                        : adapter)
                    .ToArray();
            }

            Error = null;
            await NotifyAsync();
            return true;
        }
        catch (Exception exception)
        {
            Error = Loc.Format("AgentConnectFailed", adapterId, FailureText.Describe(exception));
            await NotifyAsync();
            return false;
        }
    }


    /// <summary>Clears the last error.</summary>
    public async Task ClearErrorAsync()
    {
        if (Error is null)
        {
            return;
        }

        Error = null;
        await NotifyAsync();
    }

    /// <summary>Reports a page-level failure through the shell's error banner.</summary>
    public async Task ReportErrorAsync(string message)
    {
        Error = message;
        await NotifyAsync();
    }

    private async Task ConnectEventsAsync()
    {
        if (SelectedProjectId is null || _http.BaseAddress is null)
        {
            return;
        }

        EventsStatusMessage = null;
        try
        {
            await _events.ConnectAsync(_http.BaseAddress.ToString(), SelectedProjectId);
            // The outcome is not known yet: EventSource connects asynchronously, and the browser reports
            // both the open stream and the failure through OnEventConnectionChangedAsync. Claiming a live
            // stream here is what made the shell's badge say "SSE LIVE" over a stream that never opened.
        }
        catch (JSDisconnectedException exception)
        {
            EventsConnected = false;
            EventsStatusMessage = exception.Message;
        }
        catch (JSException exception)
        {
            EventsConnected = false;
            EventsStatusMessage = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            // JS interop is unavailable (prerender): the board still works, just without live events.
            EventsConnected = false;
            EventsStatusMessage = exception.Message;
        }

        await NotifyAsync();
    }

    /// <summary>
    /// Asks the browser to report whether this tab is on screen, and takes its word as the tab's presence.
    /// </summary>
    /// <remarks>
    /// No part of Blazor knows whether a tab is visible, and the hidden tab is the one that produced the
    /// failures this replaces: throttled, answered late, and reported as an error the person never caused.
    /// Without the subscription the tab counts as visible - the behaviour before this existed - so an interop
    /// that is not there (prerender) is a degradation, not a failure, and is reported nowhere.
    /// </remarks>
    private async Task SubscribeVisibilityAsync()
    {
        try
        {
            _visibility ??= DotNetObjectReference.Create(this);
            await _js.InvokeVoidAsync("aikoVisibility.subscribe", _visibility);
        }
        catch (JSDisconnectedException)
        {
            // The Blazor circuit is gone; there is nothing left to report to.
        }
        catch (JSException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// Applies what the browser reports about this tab, and reads the board once when the tab comes back.
    /// </summary>
    /// <remarks>
    /// The return to the tab is the moment the snapshot has to be right: minutes may have passed, and the
    /// events of a throttled tab arrive late if they arrive at all. Taking the plate away and re-reading the
    /// board in the same gesture is what makes "the message goes when the connection is there" true here as
    /// well - a daemon that is still unreachable fails this read and puts the plate straight back up. A report
    /// that changes nothing does nothing, so alt-tabbing does not turn into a stream of reads.
    /// </remarks>
    /// <param name="visible">Whether the document is on screen, as the browser reports it.</param>
    [JSInvokable]
    public async Task OnVisibilityChanged(bool visible)
    {
        // Hiding changes nothing on screen, and what was in flight for this tab has just been abandoned: the
        // return does the reading.
        if (!_presence.Apply(visible) || !visible)
        {
            return;
        }

        await CatchUpAsync();
    }

    /// <summary>
    /// Reads what a returning tab or a returning link still owes the person: the shell, if it never came back,
    /// and then the board.
    /// </summary>
    /// <remarks>
    /// Nothing here takes the plate away: a read that comes back clears the message and a read that fails leaves
    /// it, which is what keeps "the daemon is not there" on screen while it is still true. The shell is read
    /// first because a tab whose first load met a daemon that was not running has no project list - and no board
    /// to read either. A hidden tab reads nothing at all; the next return does the catch-up.
    /// </remarks>
    private async Task CatchUpAsync()
    {
        if (!_presence.CanRead)
        {
            // A hidden tab reads nothing, the shell included: a read from a throttled tab is answered late (see
            // <see cref="BoardPresence"/>), and the return asks again. The board used to be the only read kept
            // out of a hidden tab; the shell is not different just because it is read less often.
            await NotifyAsync();
            return;
        }

        if (!_shellLoaded && !await LoadShellAsync())
        {
            // The daemon is still not answering. Without the shell there is nothing else to read, and the plate
            // that says so stays where it is.
            await NotifyAsync();
            return;
        }

        await LoadBoardAsync();
        // A reconnect or a return to the tab can have missed events that never changed a card's revision:
        // a note, an artifact, a release. The pulse makes the open card and release screen re-read them.
        ExecutionPulse++;
        ReleasePulse++;
        await NotifyAsync();
    }

    /// <summary>
    /// Whether the client that is running is older than the bundle the daemon now serves.
    /// </summary>
    /// <remarks>
    /// Both sides must state a version for the answer to mean anything: a source run that serves no built
    /// bundle says nothing, and "unknown" is not the same claim as "stale".
    /// </remarks>
    /// <param name="loadedAssetsVersion">The bundle version this tab was loaded with.</param>
    /// <param name="daemonAssetsVersion">The bundle version the daemon serves now.</param>
    internal static bool IsClientStale(string? loadedAssetsVersion, string? daemonAssetsVersion) =>
        loadedAssetsVersion is { Length: > 0 } &&
        daemonAssetsVersion is { Length: > 0 } &&
        !StringComparer.Ordinal.Equals(loadedAssetsVersion, daemonAssetsVersion);

    /// <summary>
    /// Applies the stream's state as the browser reports it: the shell's live badge follows a real open
    /// connection, and a failure carries the reason instead of leaving the board quietly stale.
    /// </summary>
    private async Task OnEventConnectionChangedAsync(bool connected, string? reason)
    {
        EventsConnected = connected;
        EventsStatusMessage = connected ? null : reason;
        if (connected)
        {
            // What was in flight for the dead link is abandoned first, so a failure from it cannot arrive
            // afterwards and put the plate back up.
            _presence.Abandon();
            // A (re)connect is how a daemon restart shows up here - and a restart is exactly when the daemon
            // may serve a newer client than this tab loaded. Probing the version at that moment is what lets
            // the shell say "reload" instead of hiding the mismatch under a live badge.
            await RefreshSystemAsync();
            // The board, and the shell when this tab never got one - the daemon may have been down when it first
            // asked. Either read takes the plate away by succeeding; a daemon that is still down fails both and
            // leaves it up.
            await CatchUpAsync();
        }

        await NotifyAsync();
    }

    /// <summary>
    /// Re-reads the daemon identity and raises <see cref="UpdateAvailable"/> when the served bundle changed.
    /// </summary>
    private async Task RefreshSystemAsync()
    {
        try
        {
            var roundTrip = Stopwatch.StartNew();
            var system = await _http.GetFromJsonAsync<SystemInfo>("api/v1/system", PwaJson.Options);
            roundTrip.Stop();
            if (system is null)
            {
                return;
            }

            DaemonLatencyMs = (int)roundTrip.ElapsedMilliseconds;
            System = system;
            if (IsClientStale(_loadedAssetsVersion, system.AssetsVersion))
            {
                UpdateAvailable = true;
            }
        }
        catch (Exception)
        {
            // A failed probe must not turn the board into an error screen; the next reconnect tries again.
        }
    }

    private string? _loadedAssetsVersion;

    /// <summary>
    /// Whether the daemon serves a newer client than the one this tab loaded, so reloading is worth it.
    /// </summary>
    public bool UpdateAvailable { get; private set; }

    private async Task OnProjectEventAsync(string projectId, AikoEvent @event)
    {
        // Events are journaled and broadcast under the project's immutable id, while the route may have
        // opened the project by its readable handle. Comparing those two strings directly dropped every
        // event of a project addressed by its handle - which is exactly the URL the UI hands out - so the
        // board and the card page only moved when the page was reloaded by hand.
        if (!BelongsToOpenProject(projectId, SelectedProject))
        {
            return;
        }

        switch (@event.Type)
        {
            case AikoEventTypes.CardUpdated:
            case AikoEventTypes.RelationsUpdated:
                ScheduleBoardReload();
                break;
            case AikoEventTypes.ExecutionUpdated:
                ExecutionPulse++;
                // The stage badge on the board is read from the latest run's state, and a run that starts
                // or finishes does not change the card's own document. Reloading here is what keeps the
                // board's stage state from waiting for the next card edit.
                ScheduleBoardReload();
                await NotifyAsync();
                break;
            case AikoEventTypes.ArtifactsUpdated:
                // A note or an artifact does not change the card's own revision, so only a pulse can tell
                // an open card that there is something new to read.
                ExecutionPulse++;
                await NotifyAsync();
                break;
            case AikoEventTypes.DiscussionUpdated:
                // A note does not change the card's own revision, so only a pulse can tell an open card
                // that its feed has something new to read.
                ExecutionPulse++;
                await NotifyAsync();
                break;
            case AikoEventTypes.ReleasesUpdated:
            case AikoEventTypes.ReleasePlanUpdated:
                ReleasePulse++;
                await NotifyAsync();
                break;
            case AikoEventTypes.ExecutionLog:
                if (ReadLogLine(@event) is { } line && ExecutionLogReceived is { } logHandler)
                {
                    await logHandler(line);
                }

                break;
            case AikoEventTypes.CommandsUpdated:
                // The queue is what the card page draws beside the button that placed a command, so a
                // command an agent took has to reach the screen that is watching it - otherwise "waiting"
                // stays on the page while the work is already running.
                if (SelectedProject is { } open)
                {
                    await ReloadCommandsAsync(Uri.EscapeDataString(open.Id));
                }

                await NotifyAsync();
                break;
        }
    }

    /// <summary>Reads the line an <c>execution.log</c> event carries, or null when it is not one.</summary>
    private static ExecutionLogLine? ReadLogLine(AikoEvent @event)
    {
        try
        {
            return JsonSerializer.Deserialize<ExecutionLogLine>(@event.PayloadJson, PwaJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether an event received for <paramref name="eventProjectId"/> concerns the open project.
    /// </summary>
    /// <remarks>
    /// The comparison is deliberately made against the project's id and not against the value the route
    /// carried: the route value is a handle for people to read, and only the id is what the daemon's
    /// events carry.
    /// </remarks>
    internal static bool BelongsToOpenProject(string eventProjectId, RegisteredProject? openProject) =>
        openProject is not null &&
        StringComparer.Ordinal.Equals(eventProjectId, openProject.Id);

    /// <summary>
    /// Coalesces a burst of board events into one reload: an agent finishing a stage publishes several
    /// card updates in a row, and each one would otherwise re-read the whole board.
    /// </summary>
    private void ScheduleBoardReload()
    {
        // A hidden tab does not read the board at all. The browser throttles such a tab, so a read is answered
        // late and the client's own deadline can pass over an answer the daemon already gave - which is how a
        // minimized window reported a failure for a daemon that was answering. Events arriving meanwhile need no
        // bookkeeping: the one read the return to the tab makes covers all of them.
        if (!_presence.CanRead)
        {
            return;
        }

        CancellationToken token;
        lock (_sync)
        {
            _boardReloadDelay?.Cancel();
            _boardReloadDelay?.Dispose();
            _boardReloadDelay = new CancellationTokenSource();
            token = _boardReloadDelay.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, token);
                if (!token.IsCancellationRequested)
                {
                    await LoadBoardAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // A newer event rescheduled the reload.
            }
        });
    }

    private async Task NotifyAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (Changed is { } handler)
        {
            await handler();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _events.Received -= OnProjectEventAsync;
        _events.ConnectionChanged -= OnEventConnectionChangedAsync;
        _visibility?.Dispose();
        _visibility = null;
        lock (_sync)
        {
            _boardReloadDelay?.Cancel();
            _boardReloadDelay?.Dispose();
            _boardReloadDelay = null;
        }

        await _events.DisposeAsync();
    }
}
