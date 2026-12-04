using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Aiko.Domain.Prioritization;
using Aiko.Infrastructure.Storage;

namespace Aiko.Infrastructure.Projects;

/// <summary>
/// Project initializer: creates the .aiko structure, applies the chosen template (workflows, projections,
/// starting memory, default settings), applies the gitignore policy and runs the initial reindex.
/// </summary>
/// <remarks>
/// The template is the only source of "what a project starts as". The workflows, projections and memory
/// files that used to be hardcoded here now live in <see cref="BuiltInProjectTemplate"/>, and the settings
/// come from the template's own section or, when it leaves them out, from the global application settings.
/// Nothing is ever overwritten: a file that already exists in the project belongs to the user, so re-running
/// an init fills gaps and records provenance rather than resetting a working project.
/// </remarks>
public sealed class ProjectInitializer(
    IProjectCatalog catalog,
    IProjectReindexer reindexer,
    IAppSettingsStore settings,
    IProjectTemplateStore templates) : IProjectInitializer
{
    private const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Global lock serializing concurrent project initializations.
    /// </summary>
    private static readonly SemaphoreSlim InitializationLock = new(1, 1);

    /// <inheritdoc />
    public async ValueTask<RegisteredProject> InitializeAsync(
        InitializeProjectRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.RootPath);

        var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.RootPath));
        if (!Directory.Exists(rootPath))
        {
            throw new DirectoryNotFoundException($"Project directory does not exist: {rootPath}");
        }

        await InitializationLock.WaitAsync(cancellationToken);
        try
        {
            return await InitializeCoreAsync(request, rootPath, cancellationToken);
        }
        finally
        {
            InitializationLock.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<int> EnsureSlugsAsync(CancellationToken cancellationToken)
    {
        var registered = await catalog.ListAsync(cancellationToken);
        var taken = registered
            .Select(project => project.Slug)
            .Where(slug => !string.IsNullOrWhiteSpace(slug))
            .Select(slug => slug!)
            .ToHashSet(StringComparer.Ordinal);
        var assigned = 0;

        foreach (var project in registered.Where(item => string.IsNullOrWhiteSpace(item.Slug)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var manifestPath = Path.Combine(AikoProjectPaths.DataRoot(project.RootPath), "project.json");
            var manifest = await ReadManifestAsync(manifestPath, cancellationToken);

            // The manifest is read first: a project that already states its handle keeps it, so re-registering
            // a path after the database was deleted does not silently move every link to a new address.
            var preferred = string.IsNullOrWhiteSpace(manifest?.Slug)
                ? ProjectSlug.Derive(project.Name)
                : manifest!.Slug!;
            var slug = ProjectSlug.MakeUnique(preferred, taken.Contains);
            taken.Add(slug);

            await catalog.SaveAsync(project with { Slug = slug }, cancellationToken);
            if (manifest is not null)
            {
                await WriteJsonIfChangedAsync(
                    manifestPath,
                    manifest with { Slug = slug },
                    AikoJson.Project,
                    cancellationToken);
            }

            assigned++;
        }

        return assigned;
    }

    /// <summary>
    /// Decides which readable handle the project gets.
    /// </summary>
    /// <remarks>
    /// Three cases, and the difference between them is the point. A project that already has a slug keeps it,
    /// because re-running an init must not break a link someone published. A slug the caller typed is used
    /// as-is or refused when it is taken: quietly changing what a person typed is worse than saying no. A
    /// slug Aiko derived itself is made unique, because a user who only picked a folder should never be told
    /// their project cannot be created.
    /// </remarks>
    private async ValueTask<string> ResolveSlugAsync(
        InitializeProjectRequest request,
        ProjectManifest manifest,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(manifest.Slug))
        {
            return manifest.Slug;
        }

        if (!string.IsNullOrWhiteSpace(request.Slug))
        {
            var requested = request.Slug.Trim().ToLowerInvariant();
            if (!ProjectSlug.IsValid(requested))
            {
                throw new ArgumentException(
                    $"The project id is not usable as a slug: {request.Slug}",
                    nameof(request));
            }

            if (await catalog.IsSlugTakenAsync(requested, manifest.Id, cancellationToken))
            {
                throw new InvalidOperationException($"The project id '{requested}' is already taken.");
            }

            return requested;
        }

        var taken = (await catalog.ListAsync(cancellationToken))
            .Where(project => !StringComparer.Ordinal.Equals(project.Id, manifest.Id))
            .Select(project => project.Slug)
            .Where(slug => !string.IsNullOrWhiteSpace(slug))
            .Select(slug => slug!)
            .ToHashSet(StringComparer.Ordinal);

        return ProjectSlug.MakeUnique(ProjectSlug.Derive(manifest.Name), taken.Contains);
    }

    private async ValueTask<RegisteredProject> InitializeCoreAsync(
        InitializeProjectRequest request,
        string rootPath,
        CancellationToken cancellationToken)
    {
        var stitchRoot = AikoProjectPaths.DataRoot(rootPath);
        CreateDirectories(stitchRoot);

        // The template is resolved before the manifest, because the manifest records which template built
        // the project. An init without a choice uses the default template, which is written on first use.
        var template = request.TemplateId is { Length: > 0 } templateId
            ? await templates.ReadAsync(templateId, cancellationToken)
            : await templates.EnsureDefaultAsync(cancellationToken);

        var manifestPath = Path.Combine(stitchRoot, "project.json");
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken)
            ?? new ProjectManifest(
                CurrentSchemaVersion,
                Guid.CreateVersion7().ToString("N"),
                NormalizeProjectName(request.Name, rootPath),
                rootPath,
                request.GitPolicy ?? template.GitPolicy,
                DateTimeOffset.UtcNow,
                template.Id,
                template.Version);

        // The readable handle is settled before anything is written, so a slug that is already taken is
        // refused rather than recorded and discovered later.
        var slug = await ResolveSlugAsync(request, manifest, cancellationToken);
        if (!StringComparer.Ordinal.Equals(manifest.Slug, slug))
        {
            manifest = manifest with { Slug = slug };
        }

        await WriteJsonIfChangedAsync(
            manifestPath,
            manifest,
            AikoJson.Project,
            cancellationToken);

        await ApplyTemplateAsync(stitchRoot, template, cancellationToken);
        await WriteInitializationInstructionAsync(rootPath, template, cancellationToken);
        await WriteNewJsonAsync(
            Path.Combine(stitchRoot, "relations.json"),
            new RelationDocument(CurrentSchemaVersion, 0, []),
            AikoJson.Project,
            cancellationToken);
        await ApplyGitPolicyAsync(rootPath, manifest.GitPolicy, AikoProjectPaths.DirectoryName, cancellationToken);

        var project = new RegisteredProject(manifest.Id, manifest.Name, rootPath, slug);
        await catalog.SaveAsync(project, cancellationToken);

        // The settings snapshot is taken once, at init: afterwards the project's own file is authoritative
        // and editing the template or the global settings does not reach it.
        await CopyDefaultSettingsAsync(project, template, cancellationToken);

        await reindexer.ReindexAsync(project.Id, cancellationToken);
        return project;
    }

    /// <summary>
    /// Writes the template's documents into the project, skipping everything that already exists.
    /// </summary>
    private static async ValueTask ApplyTemplateAsync(
        string stitchRoot,
        ProjectTemplate template,
        CancellationToken cancellationToken)
    {
        foreach (var workflow in template.Workflows)
        {
            await WriteNewJsonAsync(
                Path.Combine(stitchRoot, "workflows", $"{workflow.Id}.json"),
                workflow,
                AikoJson.Project,
                cancellationToken);
        }

        foreach (var projection in template.Projections)
        {
            await WriteNewJsonAsync(
                Path.Combine(stitchRoot, "projections", $"{projection.Id}.json"),
                projection,
                AikoJson.Project,
                cancellationToken);
        }

        foreach (var document in template.MemoryFiles)
        {
            var path = Path.Combine(stitchRoot, document.RelativePath);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await WriteNewTextAsync(path, document.Content, cancellationToken);
        }
    }

    /// <summary>
    /// Copies the template's initialization instruction into the project, where an agent reads it.
    /// </summary>
    /// <remarks>
    /// Written once and never overwritten, like the rest of the template's content: the project owns its copy,
    /// and a later edit to the template does not reach back into a project that already started from it. A
    /// template without an instruction writes no file, so a project created from the built-in default has
    /// nothing to read and nothing to ignore.
    /// </remarks>
    private static async ValueTask WriteInitializationInstructionAsync(
        string rootPath,
        ProjectTemplate template,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(template.InitializationInstruction))
        {
            return;
        }

        await WriteNewTextAsync(
            AikoProjectPaths.InitializationDocument(rootPath),
            $"{template.InitializationInstruction.Trim()}{Environment.NewLine}",
            cancellationToken);
    }

    /// <summary>
    /// Gives the project its settings snapshot: the template's sections over the built-in defaults, so the
    /// project states every value it runs with and a later release cannot change its behaviour.
    /// </summary>
    private async ValueTask CopyDefaultSettingsAsync(
        RegisteredProject project,
        ProjectTemplate template,
        CancellationToken cancellationToken)
    {
        if (await settings.ReadProjectAsync(project.Id, cancellationToken) is not null)
        {
            return;
        }

        await settings.SaveProjectAsync(
            project.Id,
            new AppSettings(
                AppSettings.CurrentSchemaVersion,
                template.Settings?.Execution ?? ExecutionSettings.SafeDefault,
                template.Settings?.Priority ?? PrioritySettings.SafeDefault,
                Launch: template.Settings?.Launch),
            cancellationToken);
    }

    private static void CreateDirectories(string stitchRoot)
    {
        string[] relativePaths =
        [
            AikoProjectPaths.WorkflowsDirectoryName,
            AikoProjectPaths.ProjectionsDirectoryName,
            "memory",
            AikoProjectPaths.RuntimeDirectoryName
        ];

        Directory.CreateDirectory(stitchRoot);
        foreach (var relativePath in relativePaths)
        {
            Directory.CreateDirectory(Path.Combine(stitchRoot, relativePath));
        }
    }

    private static async ValueTask<ProjectManifest?> ReadManifestAsync(
        string manifestPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        await using var input = File.OpenRead(manifestPath);
        var manifest = await JsonSerializer.DeserializeAsync(
            input,
            ProjectJsonContext.Default.ProjectManifest,
            cancellationToken);

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
        {
            throw new InvalidDataException($"Invalid Aiko project manifest: {manifestPath}");
        }

        if (manifest.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project schema {manifest.SchemaVersion} is newer than supported schema {CurrentSchemaVersion}.");
        }

        return manifest;
    }

    private static string NormalizeProjectName(string? requestedName, string rootPath)
    {
        var name = string.IsNullOrWhiteSpace(requestedName)
            ? Path.GetFileName(rootPath)
            : requestedName.Trim();
        return string.IsNullOrWhiteSpace(name) ? "Project" : name;
    }

    private static async ValueTask ApplyGitPolicyAsync(
        string rootPath,
        ProjectGitPolicy policy,
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        if (policy == ProjectGitPolicy.Custom)
        {
            return;
        }

        // The agent MCP configurations carry the daemon's access token, so they are secrets by definition
        // and never belong in a commit - whatever the policy says about the rest of the project.
        string[] entries =
        [
            policy == ProjectGitPolicy.LocalOnly
                ? $"/{dataDirectory}/"
                : $"/{dataDirectory}/runtime/",
            "/.mcp.json",
            "/.cursor/mcp.json",
            "/.zcode/config.json",
            // The directories Aiko writes agent files into. Every install and repair rewrites them, so they are
            // projections rather than content a person edits. AGENTS.md and CLAUDE.md are deliberately absent:
            // those are shared instructions a team commits, and Aiko only adds a marked block to them.
            "/.cline/",
            "/.clinerules/",
            "/.codex/",
            "/.agents/"
        ];

        var gitIgnorePath = Path.Combine(rootPath, ".gitignore");
        var existingText = File.Exists(gitIgnorePath)
            ? await File.ReadAllTextAsync(gitIgnorePath, cancellationToken)
            : string.Empty;
        var existingLines = existingText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);

        var missing = entries.Where(entry => !existingLines.Contains(entry)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        var separator = existingText.Length > 0 && !existingText.EndsWith('\n')
            ? Environment.NewLine
            : string.Empty;
        await File.AppendAllTextAsync(
            gitIgnorePath,
            $"{separator}{string.Join(Environment.NewLine, missing)}{Environment.NewLine}",
            cancellationToken);
    }

    private static async ValueTask WriteNewJsonAsync<T>(
        string path,
        T value,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            return;
        }

        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(output, value, options, cancellationToken);
            }

            File.Move(temporaryPath, path, false);
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(temporaryPath);
        }
    }

    /// <summary>
    /// Writes a JSON document atomically when its content differs from what is already on disk.
    /// </summary>
    /// <remarks>
    /// Used for the manifest, the one file an init may update rather than only fill in: the readable handle
    /// has to be recorded on a project created before slugs existed, and that field belongs to Aiko.
    /// Everything else in the document is carried over unchanged, so a re-run still cannot clobber a working
    /// project.
    /// </remarks>
    private static async ValueTask WriteJsonIfChangedAsync<T>(
        string path,
        T value,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
    {
        var desired = JsonSerializer.Serialize(value, options);
        if (File.Exists(path) &&
            string.Equals(
                await File.ReadAllTextAsync(path, cancellationToken),
                desired,
                StringComparison.Ordinal))
        {
            return;
        }

        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, desired, cancellationToken);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static async ValueTask WriteNewTextAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, content, cancellationToken);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another initializer won the race; the existing user-owned file is authoritative.
        }
    }
}
