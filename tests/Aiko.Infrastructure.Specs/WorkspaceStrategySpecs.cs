using System.Diagnostics;
using Aiko.Application.Contracts;
using Aiko.Domain.Execution;
using Aiko.Infrastructure.Execution;
using Aiko.Infrastructure.Git;
using Aiko.Infrastructure.Storage;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// The workspace of a run: the shared checkout, or a detached git worktree of its own.
/// </summary>
public sealed class WorkspaceStrategySpecs
{
    [Fact]
    public async Task Shared_mode_uses_the_project_checkout()
    {
        var strategy = new WorkspaceStrategy(new GitClient(), new AikoDataPaths(Path.Combine(
            Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"), "data", "aiko.db")));

        var prepared = await strategy.PrepareAsync(
            "project-1",
            Path.Combine(Path.GetTempPath(), "Aiko.Specs", "project"),
            "execution-1",
            WorkspaceMode.Shared,
            CancellationToken.None);

        Assert.Equal(WorkspaceMode.Shared, prepared.Mode);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "Aiko.Specs", "project"), prepared.Path);
    }

    [Fact]
    public async Task Worktree_mode_creates_a_detached_checkout_under_the_data_directory()
    {
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        string? worktreePath = null;
        try
        {
            RunGit(project, "init", "-q");
            RunGit(project, "config", "user.email", "specs@example.test");
            RunGit(project, "config", "user.name", "Specs");
            await File.WriteAllTextAsync(Path.Combine(project, "file.txt"), "from head");
            RunGit(project, "add", "file.txt");
            RunGit(project, "commit", "-q", "-m", "initial");

            var paths = new AikoDataPaths(Path.Combine(root, "data", "aiko.db"));
            var strategy = new WorkspaceStrategy(new GitClient(), paths);

            var prepared = await strategy.PrepareAsync(
                "project-1",
                project,
                "execution-1",
                WorkspaceMode.Worktree,
                CancellationToken.None);

            worktreePath = prepared.Path;
            Assert.Equal(WorkspaceMode.Worktree, prepared.Mode);
            Assert.Equal(paths.WorktreeDirectory("project-1", "execution-1"), prepared.Path);
            Assert.True(Directory.Exists(prepared.Path));
            // A worktree's .git is a file pointing back at the main repository, not a directory.
            Assert.True(File.Exists(Path.Combine(prepared.Path, ".git")));
            Assert.Equal("from head", await File.ReadAllTextAsync(Path.Combine(prepared.Path, "file.txt")));
        }
        finally
        {
            if (worktreePath is not null)
            {
                try
                {
                    // A worktree is registered in the main repository; remove it before deleting the root.
                    RunGit(project, "worktree", "remove", "--force", worktreePath);
                }
                catch
                {
                    // The assertions already ran; cleanup is best-effort.
                }
            }

            if (Directory.Exists(root))
            {
                DeleteDirectory(root);
            }
        }
    }

    [Fact]
    public async Task Worktree_mode_refuses_a_directory_that_is_not_a_repository()
    {
        var root = Path.Combine(Path.GetTempPath(), "Aiko.Specs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var paths = new AikoDataPaths(Path.Combine(root, "data", "aiko.db"));
            var strategy = new WorkspaceStrategy(new GitClient(), paths);

            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await strategy.PrepareAsync(
                    "project-1",
                    root,
                    "execution-1",
                    WorkspaceMode.Worktree,
                    CancellationToken.None));

            Assert.Contains("not a git repository", refusal.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// Deletes a temporary tree even when git left a read-only file behind: Windows refuses to remove a
    /// directory holding one, and a spec's cleanup must not fail the assertions it already made.
    /// </summary>
    private static void DeleteDirectory(string path)
    {
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, true);
    }

    private static void RunGit(string directory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("git could not be started.");
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(process.StandardError.ReadToEnd());
        }
    }
}
