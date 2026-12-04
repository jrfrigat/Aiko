using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Aiko.Infrastructure.Settings;
using Aiko.Infrastructure.Storage;
using Aiko.Server.Contracts;

namespace Aiko.Server.Mcp;

/// <summary>
/// Maintenance MCP tools backing the global /aiko-doctor, /aiko-repair, /aiko-settings,
/// /aiko-backup and /aiko-token skills.
/// </summary>
[McpServerToolType]
internal sealed class MaintenanceTools(
    IProjectCatalog catalog,
    IProjectReindexer reindexer,
    IAppSettingsService appSettings,
    IProjectTemplateStore templates,
    AikoDataPaths dataPaths,
    IWorkshopDiagnostics diagnostics,
    IProjectIntegrityCheck integrity,
    AccessTokenStore tokenStore)
{
    [McpServerTool(Name = "aiko_doctor", Title = "Diagnose Aiko")]
    [Description(
        "Returns a diagnostics report: data, access token, port, registered projects and agent configurations "
        + "that point at an old endpoint. Pass a projectId to inspect one project. Changes nothing.")]
    public async Task<string> DoctorAsync(
        [Description("Optional project id; omit to inspect every registered project.")]
        [Optional] string? projectId,
        CancellationToken cancellationToken)
    {
        var report = await diagnostics.InspectAsync(projectId, cancellationToken);

        var summary = new StringBuilder();
        foreach (var finding in report.Findings)
        {
            summary.Append(finding.Severity switch
            {
                DiagnosticSeverity.Error => "error   ",
                DiagnosticSeverity.Warning => "warning ",
                _ => "ok      "
            });
            summary.AppendLine(finding.Summary);
            if (!string.IsNullOrWhiteSpace(finding.Detail))
            {
                summary.AppendLine("          " + finding.Detail);
            }
        }

        summary.AppendLine(report.HasProblems
            ? "Problems found. Agent configurations are repaired with `aiko repair --fix`."
            : "Everything looks healthy.");
        return summary.ToString();
    }

    [McpServerTool(Name = "aiko_verify_project", Title = "Verify Aiko project data")]
    [Description(
        "Checks a project's .aiko data: whether every document can be read, and whether any file differs from "
        + "the baseline the user sealed, is gone, or appeared since. Read-only; a new baseline is sealed with "
        + "`aiko verify --seal`, which only the user runs.")]
    public async Task<string> VerifyProjectAsync(
        [Description("Project id.")]
        string projectId,
        CancellationToken cancellationToken)
    {
        var report = await integrity.VerifyAsync(projectId, cancellationToken);

        var summary = new StringBuilder();
        foreach (var finding in report.Findings)
        {
            summary.Append(finding.Severity switch
            {
                DiagnosticSeverity.Error => "error   ",
                DiagnosticSeverity.Warning => "warning ",
                _ => "ok      "
            });
            summary.AppendLine($"{finding.Path} - {finding.Summary}");
        }

        summary.AppendLine(report.HasProblems
            ? $"Problems found in {report.ProjectName}. Report them to the user; only the user seals a new " +
              "baseline, with `aiko verify --seal`."
            : $"{report.ProjectName} is intact: {report.ComparedFiles} file(s) match the baseline sealed " +
              $"{report.SealedAt:u}.");
        return summary.ToString();
    }

    [McpServerTool(Name = "aiko_reindex", Title = "Reindex Aiko project")]
    [Description("Rebuilds a project's SQLite projections from its .aiko files.")]
    public async Task<string> ReindexAsync(
        [Description("Project id.")]
        string projectId,
        CancellationToken cancellationToken)
    {
        var result = await reindexer.ReindexAsync(projectId, cancellationToken);
        return $"Reindexed project {projectId}: {result.Cards} cards, {result.Relations} relations, {result.MemoryDocuments} memory documents.";
    }

    [McpServerTool(Name = "aiko_backup", Title = "Backup Aiko project")]
    [Description("Creates a zip archive of the project's .aiko directory and returns its path.")]
    public async Task<string> BackupAsync(
        [Description("Project id.")]
        string projectId,
        CancellationToken cancellationToken)
    {
        var project = await catalog.FindAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"Unknown Aiko project: {projectId}");
        var source = AikoProjectPaths.DataRoot(project.RootPath);
        if (!Directory.Exists(source))
        {
            throw new InvalidOperationException($"The project has no .aiko directory at {source}.");
        }

        var backupDirectory = Path.Combine(Path.GetDirectoryName(dataPaths.DatabasePath)!, "backups");
        Directory.CreateDirectory(backupDirectory);
        var target = Path.Combine(backupDirectory, $"{projectId}-{DateTime.UtcNow:yyyyMMddHHmmss}.zip");
        await Task.Run(() => ZipFile.CreateFromDirectory(source, target), cancellationToken);
        return $"Backup created: {target}";
    }

    [McpServerTool(Name = "aiko_token", Title = "Show Aiko access token")]
    [Description("Returns the local access token used to authenticate REST/MCP clients.")]
    public async Task<string> TokenAsync(CancellationToken cancellationToken) =>
        await tokenStore.GetOrCreateAsync(cancellationToken);

    [McpServerTool(Name = "aiko_get_settings", Title = "Get Aiko settings")]
    [Description("Returns the effective settings; pass a projectId for project settings, or omit for global.")]
    public async Task<string> GetSettingsAsync(
        [Description("Optional project id; omit for global settings.")]
        [Optional] string? projectId,
        CancellationToken cancellationToken)
    {
        var view = await appSettings.LoadAsync(projectId, cancellationToken);
        return JsonSerializer.Serialize(view, ServerJsonContext.Default.AppSettingsView);
    }

    [McpServerTool(Name = "aiko_update_settings", Title = "Update Aiko settings")]
    [Description(
        "Writes settings. Name exactly one target: `projectId` for the project's own document, `templateId` "
        + "for the defaults new projects are created from. `settings` is the AppSettings document as JSON; a "
        + "section left out falls back to the built-in default, and execution policies are the user's to set "
        + "on the Settings screen.")]
    public async Task<string> UpdateSettingsAsync(
        [Description("Project whose own settings are written; omit when writing a template.")]
        [Optional] string? projectId,
        [Description("Template whose defaults for new projects are written; omit when writing a project.")]
        [Optional] string? templateId,
        [Description("The AppSettings document as JSON, for example {\"execution\":{\"maxConcurrentRuns\":2}}.")]
        string settings,
        CancellationToken cancellationToken)
    {
        var forProject = !string.IsNullOrWhiteSpace(projectId);
        var forTemplate = !string.IsNullOrWhiteSpace(templateId);
        if (forProject == forTemplate)
        {
            // Neither and both are equally ambiguous, and there is no safe default to pick: a template never
            // reaches a project that already exists, so guessing here is how a caller edits the wrong thing.
            throw new ArgumentException(
                "Name exactly one target: `projectId` for a project's own settings, or `templateId` for the " +
                "defaults new projects start from.");
        }

        AppSettings document;
        try
        {
            document = JsonSerializer.Deserialize(settings, ServerJsonContext.Default.AppSettings)
                ?? throw new ArgumentException("The settings document is empty.");
        }
        catch (JsonException exception)
        {
            throw new ArgumentException($"The settings document is not valid JSON: {exception.Message}");
        }

        if (forTemplate)
        {
            ProjectTemplate template;
            try
            {
                template = await templates.ReadAsync(templateId!, cancellationToken);
            }
            catch (FileNotFoundException)
            {
                throw new KeyNotFoundException($"Unknown settings template: {templateId}");
            }

            RefusePolicyChange(template.Settings?.Execution ?? ExecutionSettings.SafeDefault, document.Execution);
            RefuseLaunchPolicyChange(template.Settings?.Launch, document.Launch);

            // One version for the whole document, exactly as the REST write does it: the settings are part of
            // the template's content, and a project records which version of it it was created from.
            await templates.WriteAsync(
                template with { Settings = document, Version = template.Version + 1 },
                cancellationToken);
            return JsonSerializer.Serialize(
                await templates.ReadAsync(templateId!, cancellationToken),
                ServerJsonContext.Default.ProjectTemplate);
        }

        RefusePolicyChange(
            await appSettings.GetEffectiveExecutionAsync(projectId!, cancellationToken),
            document.Execution);
        RefuseLaunchPolicyChange(
            (await appSettings.LoadAsync(projectId, cancellationToken)).Snapshot?.Launch,
            document.Launch);
        await appSettings.SaveProjectAsync(projectId!, document, cancellationToken);

        // The answer is the effective view rather than the document that was sent: it is the same shape
        // `aiko_get_settings` returns, so the caller can see the write took and where each value came from.
        return JsonSerializer.Serialize(
            await appSettings.LoadAsync(projectId, cancellationToken),
            ServerJsonContext.Default.AppSettingsView);
    }

    /// <summary>
    /// Refuses a document that would change an execution policy. The policies say which decisions the user keeps
    /// - an agent that could set them to "allow" would make every "ask" an "allow". A section left out falls
    /// back to the built-in default, so that is compared too.
    /// </summary>
    private static void RefusePolicyChange(ExecutionSettings current, ExecutionSettings? requested)
    {
        var next = requested ?? ExecutionSettings.SafeDefault;
        var changed = new List<string>();
        if (next.ScopeOverlapPolicy != current.ScopeOverlapPolicy)
        {
            changed.Add("scopeOverlapPolicy");
        }

        if (next.SharedCheckoutCommitPolicy != current.SharedCheckoutCommitPolicy)
        {
            changed.Add("sharedCheckoutCommitPolicy");
        }

        if (next.SharedCheckoutPushPolicy != current.SharedCheckoutPushPolicy)
        {
            changed.Add("sharedCheckoutPushPolicy");
        }

        if (next.ScopeExpansionPolicy != current.ScopeExpansionPolicy)
        {
            changed.Add("scopeExpansionPolicy");
        }

        if (changed.Count > 0)
        {
            throw new InvalidOperationException(
                $"The execution policies are the user's decision, so an agent cannot change them ({string.Join(", ", changed)}). "
                + "Ask the user to change them on the Settings screen, and send the current values when writing other settings.");
        }
    }

    /// <summary>
    /// Refuses a settings write that would change the agent launch mode. The two are compared as stored
    /// sections, not as effective values: dropping the section is a different statement from stating
    /// <c>Manual</c>, because the former inherits the installation's mode and the latter pins the project.
    /// </summary>
    private static void RefuseLaunchPolicyChange(LaunchSettings? current, LaunchSettings? requested)
    {
        if (Equals(current, requested))
        {
            return;
        }

        throw new InvalidOperationException(
            "The agent launch mode is the user's decision, so an agent cannot change it. Ask the user to "
            + "change it on the Settings screen, and send the current launch section when writing other settings.");
    }
}