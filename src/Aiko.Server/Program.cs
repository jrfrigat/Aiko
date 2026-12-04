using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Application.Releases;
using Aiko.Infrastructure.Agents;
using Aiko.Infrastructure.Cards;
using Aiko.Infrastructure.Commands;
using Aiko.Infrastructure.Diagnostics;
using Aiko.Infrastructure.Discussion;
using Aiko.Infrastructure.Execution;
using Aiko.Infrastructure.Events;
using Aiko.Infrastructure.Git;
using Aiko.Infrastructure.Logging;
using Aiko.Infrastructure.Memory;
using Aiko.Infrastructure.Models;
using Aiko.Infrastructure.Projects;
using Aiko.Infrastructure.Release;
using Aiko.Infrastructure.Releases;
using Aiko.Infrastructure.Relations;
using Aiko.Infrastructure.Settings;
using Aiko.Infrastructure.Storage;
using Aiko.Server;
using Aiko.Server.Contracts;
using Aiko.Server.Diagnostics;
using Aiko.Server.Endpoints;
using Aiko.Server.ErrorHandling;
using Aiko.Server.Mcp;
using Aiko.Server.Security;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
#if DEBUG
// Serving the cockpit straight from the PWA project's wwwroot is a development convenience, and it must not
// overrule a web root that was asked for: once the project's static web assets are in the output they win
// that path, so a caller that supplied its own index.html got the project's file instead - and a spec that
// asserts on its own marker went red as soon as the solution had been built as a whole (TASK-342).
if (Environment.GetEnvironmentVariable("ASPNETCORE_WEBROOT") is not { Length: > 0 })
{
    builder.WebHost.UseStaticWebAssets();
}
#endif

// A daemon started in the background has no console: AIKO_LOG_FILE gives it a file instead, so the
// question "why did it stop?" has an answer in the daemon's own words - including the host's own
// "Application is shutting down", which is the difference between being asked to stop and being killed.
if (Environment.GetEnvironmentVariable("AIKO_LOG_FILE") is { Length: > 0 } logFilePath)
{
    // The bounds are the installation's own, and they are read here because the logger is built before the
    // service container exists. A log that rotated at a size nobody chose would be a setting in name only.
    // Read synchronously on purpose: it is one small file, and it happens before anything is serving.
    var daemonSettings = new DaemonEndpointConfiguration(AikoDataPaths.FromEnvironment())
        .TryReadAsync()
        .AsTask()
        .GetAwaiter()
        .GetResult();
    builder.Logging.AddProvider(new FileLoggerProvider(
        logFilePath,
        daemonSettings?.EffectiveLogs ?? LogRetentionSettings.Default));
}

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, ServerJsonContext.Default));
builder.Services.AddHttpContextAccessor();
var dataPaths = AikoDataPaths.FromEnvironment();
builder.Services.AddSingleton(dataPaths);
builder.Services.AddSingleton<AccessTokenStore>();
builder.Services.AddSingleton<DaemonAccessToken>();
builder.Services.AddSingleton<PairingService>();
builder.Services.AddSingleton<DaemonEndpointConfiguration>();
builder.Services.AddSingleton<AikoDatabase>();
builder.Services.AddSingleton<IProjectCatalog, SqliteProjectCatalog>();
builder.Services.AddSingleton<IDirectoryBrowser, DirectoryBrowser>();
builder.Services.AddSingleton<IWorkshopDiagnostics, WorkshopDoctor>();
builder.Services.AddSingleton<IProjectIntegrityCheck, FileProjectIntegrity>();
builder.Services.AddSingleton<IProjectInitializer, ProjectInitializer>();
builder.Services.AddSingleton<IProjectTemplateStore, FileProjectTemplateStore>();
builder.Services.AddSingleton<IProjectTemplateApplier, ProjectTemplateApplier>();
builder.Services.AddSingleton<IGitClient, GitClient>();
// The daemon's first outbound HTTP client. Registered as one instance rather than through
// AddHttpClient, because it is used for a single HEAD probe and owns no handler pipeline of its own; the
// timeout is a backstop under the provider's own ten-second cap.
builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
builder.Services.AddSingleton<GitHubReleaseProbe>();
builder.Services.AddSingleton<IGitRefReader, GitRefReader>();
builder.Services.AddSingleton<IReleaseInfoProvider, ReleaseInfoProvider>();
builder.Services.AddSingleton<IProjectAnalytics, SqliteProjectAnalytics>();
builder.Services.AddSingleton<IDaemonTelemetry, SqliteDaemonTelemetry>();
builder.Services.AddSingleton<ICardDiscussionStore, FileCardDiscussionStore>();
builder.Services.AddSingleton<IIdempotencyStore, Aiko.Infrastructure.Idempotency.FileIdempotencyStore>();
builder.Services.AddSingleton<ICardCommandStore, FileCardCommandStore>();
// The release history is a document of the project rather than a projection of the database: it holds the
// answer to what went into v0.1.3, which nothing else in Aiko knows, so losing it would lose that answer.
builder.Services.AddSingleton<IReleaseStore, FileReleaseStore>();
// The release plan is that history's planned counterpart, and a document of the project for the same
// reason: it holds what each version is waiting for, which nothing else in Aiko knows.
builder.Services.AddSingleton<IReleasePlanStore, FileReleasePlanStore>();
// What a version is waiting for is read from the live cards on every call, so the reader is a service of its
// own rather than state kept beside the plan.
builder.Services.AddSingleton<ReleasePlanReadinessProjector>();
// The inflow is one service because both doors that create a card call it: a card made on the screen and a
// card made by an agent must go to the same place, or the two disagree about what a release is waiting for.
builder.Services.AddSingleton<ReleasePlanInflow>();
builder.Services.AddSingleton<IProjectDefinitionStore, FileProjectDefinitionStore>();
builder.Services.AddSingleton<IProjectGitPolicyReader, FileProjectGitPolicyReader>();
builder.Services.AddSingleton<IProjectLinkStore, FileProjectLinkStore>();
builder.Services.AddSingleton<ICardStore, FileCardStore>();
builder.Services.AddSingleton<ICardBlockers, CardBlockerReader>();
builder.Services.AddSingleton<ICardArtifactStore, FileCardArtifactStore>();
builder.Services.AddSingleton<IArtifactOpener, ProcessArtifactOpener>();
builder.Services.AddSingleton<IRelationStore, FileRelationStore>();
builder.Services.AddSingleton<IMemoryStore, FileMemoryStore>();
// The queue of memory proposals: an agent proposes, a person decides, and only an approval reaches the
// memory store above.
builder.Services.AddSingleton<IMemoryCandidateStore, FileMemoryCandidateStore>();
builder.Services.AddSingleton<IProjectReindexer, ProjectReindexer>();
builder.Services.AddSingleton<IAppSettingsStore, FileAppSettingsStore>();
builder.Services.AddSingleton<IAppSettingsService, AppSettingsService>();
// The semantic memory module: off unless a project turns it on in its settings, and it loads a model only when
// it is about to embed something, so a machine that never enables it never pays for a session or a download.
builder.Services.AddSingleton<BuiltInEmbeddingModelCatalog>();
builder.Services.AddSingleton<IEmbeddingProviderFactory, OnnxEmbeddingProviderFactory>();
builder.Services.AddSingleton<IMemorySemanticSearch, MemorySemanticSearch>();
builder.Services.AddSingleton<AikoEventBroadcaster>();
builder.Services.AddSingleton<IAikoEventPublisher, SqliteAikoEventPublisher>();
builder.Services.AddSingleton<IAikoEventStore, SqliteAikoEventStore>();
builder.Services.AddSingleton<EventJournalRetention>();
builder.Services.AddSingleton<IWorkspaceStrategy, WorkspaceStrategy>();
builder.Services.AddSingleton<IExecutionCoordinator, SqliteExecutionCoordinator>();
builder.Services.AddSingleton<IExecutionLogStore, SqliteExecutionLogStore>();
builder.Services.AddSingleton<AgentLaunchRegistry>();
builder.Services.AddSingleton<IClaudeCodeAction, CapastrumClaudeCodeAction>();
builder.Services.AddSingleton<IAgentProcessRunner, AgentProcessRunner>();
builder.Services.AddSingleton<IExecutionLaunchService, ExecutionLaunchService>();
builder.Services.AddSingleton<ExecutionRecoveryService>();
builder.Services.AddHostedService<ExecutionRecoveryHostedService>();
builder.Services.AddSingleton<IActivityReport, SqliteActivityReport>();
// Every built-in adapter, taken from the one list Aiko keeps of them: an adapter added there is offered
// by the daemon, the CLI and the installer at once, instead of landing in one host and missing its
// neighbour - which is how a screen comes to offer an agent the repair never rewrites.
foreach (var adapter in AgentAdapters.CreateBuiltIn())
{
    builder.Services.AddSingleton(typeof(IAgentAdapter), adapter);
}

builder.Services.AddSingleton<IUnifiedAgentInstaller, UnifiedAgentInstaller>();
builder.Services.AddSingleton<IAgentConfigStore, FileAgentConfigStore>();
builder.Services.AddSingleton<IAgentConfigService, AgentConfigService>();
builder.Services.AddSingleton<IAgentTransportHealth, ExecutableAgentTransportHealth>();
builder.Services.AddSingleton<IAgentSessionCounter, ZeroAgentSessionCounter>();
builder.Services.AddSingleton<IAgentRegistry, AgentRegistry>();
builder.Services.AddSingleton<IAgentDeliveryStore, FileAgentDeliveryStore>();
builder.Services.AddSingleton<IAgentDispatchQueue, AgentDispatchQueue>();
builder.Services.AddSingleton<IAcpClientFactory, CapastrumAcpClientFactory>();
builder.Services.AddSingleton<IAgentTransport, CapastrumAcpAgentTransport>();
builder.Services.AddSingleton<IAgentTransport, SdkAgentTransport>();
builder.Services.AddSingleton<IAgentMcpEndpoint, DaemonAgentMcpEndpoint>();
builder.Services.AddSingleton(_ => new ScopedAccessTokenStore());
builder.Services.AddSingleton<AgentDispatchService>();
builder.Services.AddHostedService<AgentDispatchHostedService>();
builder.Services
    .AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<ProjectContextTools>()
    .WithTools<CardTools>()
    .WithTools<ExecutionTools>()
    .WithTools<MemoryTools>()
    // The queue of memory proposals: an agent proposes, a person decides, and only an approval is stored.
    .WithTools<MemoryCandidateTools>()
    // The command queue and the board are the agent's half of the two channels a screen writes to, so a
    // tool type left out here is a screen whose request no agent can ever read. The MCP suite lists every
    // one of them, which is what keeps a missing registration from passing unnoticed.
    .WithTools<CommandTools>()
    .WithTools<BoardTools>()
    .WithTools<WorkQueueTools>()
    // The federated view across the projects this one is linked to.
    .WithTools<LinkedWorkTools>()
    // Reading the release history and recording a release: the procedure a project's scheme describes ends in
    // a record, and the next release reads it to see what has shipped since.
    .WithTools<ReleaseTools>()
    // Planning a release is the other half of recording it: the composition is chosen before the tag, and the
    // plan is closed when the record is written.
    .WithTools<ReleasePlanTools>()
    .WithTools<DaemonTools>()
    .WithTools<MaintenanceTools>()
    // A tool that throws otherwise reaches the agent as "An error occurred invoking 'aiko_start_stage'",
    // with the real cause left in the daemon's log where the agent cannot see it. Handing the message back
    // as the error result is what lets an agent name the reason - an unknown card, a refused start, a
    // constraint the store reported - and either act on it or tell the user, instead of guessing. What is
    // handed back is the daemon's own words only: a message the runtime wrote describes the machine, so that
    // one is left to the MCP layer, which answers the agent in general terms and records the cause in the
    // log (TASK-162).
    .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, cancellationToken) =>
    {
        try
        {
            return await next(request, cancellationToken);
        }
        catch (Exception exception) when (
            exception is not OperationCanceledException && ErrorText.IsOurs(exception))
        {
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = exception.Message }]
            };
        }
    }));

var app = builder.Build();

await app.Services.GetRequiredService<AikoDatabase>().InitializeAsync();
// The event journal is trimmed once per daemon start: the daemon is its only writer, so startup is the one
// moment nothing else is appending to it. What went is written back into the journal as a marker, so a
// replay that finds a gap can point at the reason.
var retention = (await app.Services
        .GetRequiredService<DaemonEndpointConfiguration>()
        .TryReadAsync(CancellationToken.None))
    ?.EffectiveLogs ?? LogRetentionSettings.Default;
var journalTrim = await app.Services
    .GetRequiredService<EventJournalRetention>()
    .TrimAsync(retention, CancellationToken.None);
if (journalTrim.Trimmed)
{
    app.Logger.LogInformation(
        "Trimmed {Removed} event journal rows of {Projects} project(s) older than {Cutoff:u}.",
        journalTrim.Removed,
        journalTrim.Projects,
        journalTrim.CutoffUtc);
}
// Projects created before slugs existed get their readable handle here, so their URLs become readable
// without anyone re-registering them. A handle already stated in the project's manifest wins, so this is
// idempotent and `aiko repair --fix` performs the same step.
await app.Services.GetRequiredService<IProjectInitializer>().EnsureSlugsAsync(CancellationToken.None);
// Cards of a project made before they moved under .aiko/workflows are filed the new way here: an upgrade
// path like the readable handle above - it runs once per project, says what it moved, and a second start
// finds nothing left to do. Cards stay readable from the old place, so a failure here costs tidiness, not
// the board: the diagnosis names what could not be moved.
foreach (var project in await app.Services
             .GetRequiredService<IProjectCatalog>()
             .ListAsync(CancellationToken.None))
{
    var migration = CardLayoutMigrator.Migrate(project.RootPath);
    if (migration.Moved.Count > 0)
    {
        app.Logger.LogInformation(
            "Aiko: {Project}: filed {Count} card collection(s) under .aiko/workflows ({Collections}).",
            project.Name,
            migration.Moved.Count,
            string.Join(", ", migration.Moved));
    }

    foreach (var collection in migration.Failed)
    {
        app.Logger.LogWarning(
            "Aiko: {Project}: card collection {Collection} could not be moved; its cards stay readable " +
            "where they are.",
            project.Name,
            collection);
    }

    // Workflows of a project made before the reserved-stage rule are brought to it here, and before the
    // reindex below: the engine refuses to read a pipeline that does not begin with backlog and end with
    // done, so a project left un-migrated would come back as no pipelines at all rather than as an old shape.
    var stageMigration = WorkflowStageMigrator.Migrate(project.RootPath);
    if (stageMigration.Repaired.Count > 0)
    {
        app.Logger.LogInformation(
            "Aiko: {Project}: brought {Count} workflow(s) to the reserved-stage rule ({Workflows}).",
            project.Name,
            stageMigration.Repaired.Count,
            string.Join(", ", stageMigration.Repaired));
    }

    foreach (var workflow in stageMigration.Failed)
    {
        app.Logger.LogWarning(
            "Aiko: {Project}: workflow {Workflow} still breaks the reserved-stage rule and could not be " +
            "repaired; run `aiko doctor` to see what it needs.",
            project.Name,
            workflow);
    }

    // The board is a projection of the project's files, and the files change while the daemon is away - a git
    // pull, a checkout, a save cut short. Rebuilding it here is what keeps the board from starting on revisions
    // that are no longer there. A project that cannot be read is reported and left alone: one broken project
    // must not keep the daemon from starting for the others.
    try
    {
        await app.Services
            .GetRequiredService<IProjectReindexer>()
            .ReindexAsync(project.Id, CancellationToken.None);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                         or System.Text.Json.JsonException or ArgumentException
                                         or InvalidOperationException or KeyNotFoundException)
    {
        app.Logger.LogWarning(
            exception,
            "Aiko: {Project}: the board could not be rebuilt from the project's files at start; it shows what " +
            "it had. Run `aiko reindex {ProjectId}` once the files are readable.",
            project.Name,
            project.Id);
    }
}
var configuredUrl = builder.Configuration["AIKO_URL"];
var serverBaseUri = !string.IsNullOrWhiteSpace(configuredUrl)
    ? ValidateExplicitServerUrl(configuredUrl)
    : (await app.Services
        .GetRequiredService<DaemonEndpointConfiguration>()
        .LoadOrCreateAsync(
            ParseRequestedPort(builder.Configuration["AIKO_PORT"]),
            CancellationToken.None))
        .BaseUri;

var insecure = string.Equals(
    builder.Configuration["AIKO_INSECURE"],
    "1",
    StringComparison.OrdinalIgnoreCase);
var configuredToken = builder.Configuration["AIKO_TOKEN"];
if (!string.IsNullOrWhiteSpace(configuredToken) &&
    configuredToken.Trim().Length < AccessTokenStore.MinimumLength)
{
    // A token that short is not a weaker token but no token: authentication compares for equality, and an
    // empty header would be equal to an empty token. The daemon does not own the environment, so it cannot
    // replace the value - refusing to start is the only honest answer (TASK-159).
    await Console.Error.WriteLineAsync(
        $"AIKO_TOKEN is shorter than {AccessTokenStore.MinimumLength} characters, which is no protection at " +
        "all. Unset it to let the daemon keep its own token, or set one of at least that length.");
    return 1;
}

var accessToken = string.IsNullOrWhiteSpace(configuredToken)
    ? await app.Services.GetRequiredService<AccessTokenStore>().GetOrCreateAsync()
    : configuredToken.Trim();
// Agent configurations have to carry the token the middleware actually checks, and AIKO_TOKEN can differ
// from what the token file holds, so the resolved value is handed to the writers.
app.Services.GetRequiredService<DaemonAccessToken>().Value = accessToken;
var pairingService = app.Services.GetRequiredService<PairingService>();
// The seeded code is a convenience for tests, so it is honoured in a Debug build or on a daemon that refuses
// to authenticate anyway. In a release build with authentication on, an environment variable must not be able
// to open the cockpit: a seeded code would be a code nobody was ever shown (TASK-159).
var seededPairingAllowed =
#if DEBUG
    true;
#else
    insecure;
#endif
if (seededPairingAllowed && builder.Configuration["AIKO_PAIR_CODE"] is { Length: > 0 } seededPairingCode)
{
    pairingService.Seed(seededPairingCode);
}

if (!insecure)
{
    Console.WriteLine($"Aiko pairing URL: {serverBaseUri}#pair={pairingService.GenerateCode()}");
}

app.UseApiExceptionMapping();

app.Use(async (context, next) =>
{
    if (!IsLoopbackHost(context.Request.Host.Host))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("Aiko accepts loopback hosts only.");
        return;
    }

    // Only the daemon's own page: another program on this machine is another origin, whatever its host says,
    // and a loopback origin on any port used to pass.
    var origin = context.Request.Headers.Origin.ToString();
    if (!string.IsNullOrWhiteSpace(origin) && !IsOwnOrigin(origin, serverBaseUri))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("Only the daemon's own page may call it.");
        return;
    }

    // What the browser says about where a request comes from. Another port of localhost is "same-site" to it,
    // which is exactly the neighbour this boundary keeps out; a request without the header is not a browser's.
    var fetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
    if (StringComparer.OrdinalIgnoreCase.Equals(fetchSite, "cross-site") ||
        StringComparer.OrdinalIgnoreCase.Equals(fetchSite, "same-site"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("Requests from other sites are not allowed.");
        return;
    }

    // No page may frame the board: a framed page is one a click can be tricked into.
    context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
    context.Response.Headers.XFrameOptions = "DENY";

    await next(context);
});

var scopedTokens = app.Services.GetRequiredService<ScopedAccessTokenStore>();
app.UseAikoAuthentication(accessToken, enabled: !insecure, scopedTokens);

app.MapStaticAssets();

app.MapSystemEndpoints(serverBaseUri);
app.MapProjectEndpoints();
app.MapBoardEndpoints();
app.MapWorkflowEndpoints();
app.MapCardEndpoints();
app.MapExecutionEndpoints();
app.MapCommandEndpoints();
app.MapGitEndpoints();
app.MapArtifactEndpoints();
app.MapMemoryEndpoints();
app.MapAgentEndpoints();
app.MapSettingsEndpoints();
app.MapReleaseEndpoints();
app.MapReleasePlanEndpoints();
app.MapLinkEndpoints();
app.MapEventEndpoints();
app.MapActivityEndpoints();
app.MapFileSystemEndpoints();

app.MapPost(
    "/api/v1/auth/pair",
    (PairRequest request, HttpContext context) =>
    {
        if (!pairingService.TryConsume(request.Code))
        {
            return Results.Unauthorized();
        }

        context.Response.Cookies.Append("aiko_session", accessToken, new CookieOptions
        {
            HttpOnly = true,
            // Deliberately not Secure: the daemon serves plain HTTP on the loopback interface, and a Secure
            // cookie is never sent back over http, which would leave the UI permanently unauthenticated. The
            // loopback binding is the control that keeps this session off any network.
            SameSite = SameSiteMode.Strict,
            IsEssential = true
        });
        return Results.Ok();
    });

app.MapPost(
    "/api/v1/auth/pair-request",
    () => TypedResults.Ok(new PairResponse(pairingService.GenerateCode())));

app.MapMcp("/mcp/projects/{projectId}");
app.MapMcp("/mcp");
app.Map("/api/{**rest}", () => Results.NotFound());
// Anything that is not a real file or an endpoint of the daemon's own is the cockpit's page: the fallback
// is named with an explicit catch-all pattern, because the overload without one - MapFallbackToFile
// ("index.html") - expands to "{*path:nonfile}", and the nonfile constraint refuses any last segment that
// looks like a file name. A release is always vX.Y.Z, so that is where it was seen, and it was a 404 there
// until TASK-335 while its trailing-slash twin answered 200.
app.MapFallbackToFile("{*path}", "index.html");

app.Urls.Add(serverBaseUri.ToString());

// The daemon's own run is recorded before it serves and closed when it stops: a row left open is what
// "crashed last time" looks like, and the daemon screen reports those counts.
var telemetry = app.Services.GetRequiredService<IDaemonTelemetry>();
await telemetry.StartAsync(CancellationToken.None);
app.Lifetime.ApplicationStopping.Register(() =>
    telemetry.StopAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult());

await app.RunAsync();
// The exit code is stated because one path above refuses to start and returns 1: a top-level program that
// returns a value on one path has to return one on every path (TASK-159).
return 0;

// The daemon's own origin: its scheme and port, on any spelling of loopback the browser may use for it.
static bool IsOwnOrigin(string origin, Uri serverBaseUri) =>
    Uri.TryCreate(origin, UriKind.Absolute, out var originUri) &&
    originUri.IsLoopback &&
    StringComparer.OrdinalIgnoreCase.Equals(originUri.Scheme, serverBaseUri.Scheme) &&
    originUri.Port == serverBaseUri.Port;

static bool IsLoopbackHost(string host) =>
    StringComparer.OrdinalIgnoreCase.Equals(host, "localhost") ||
    StringComparer.Ordinal.Equals(host, "127.0.0.1") ||
    StringComparer.Ordinal.Equals(host, "::1");

static int? ParseRequestedPort(string? configuredPort)
{
    if (string.IsNullOrWhiteSpace(configuredPort))
    {
        return null;
    }

    return int.TryParse(configuredPort, out var port)
        ? port
        : throw new InvalidDataException("AIKO_PORT must be an integer.");
}

static Uri ValidateExplicitServerUrl(string configuredUrl)
{
    if (!Uri.TryCreate(configuredUrl, UriKind.Absolute, out var uri) ||
        !uri.IsLoopback ||
        uri.Scheme != Uri.UriSchemeHttp ||
        !string.IsNullOrEmpty(uri.UserInfo) ||
        !string.IsNullOrEmpty(uri.Query) ||
        !string.IsNullOrEmpty(uri.Fragment) ||
        uri.AbsolutePath != "/")
    {
        throw new InvalidDataException(
            "AIKO_URL must be an absolute loopback HTTP origin without a path.");
    }

    return uri;
}
