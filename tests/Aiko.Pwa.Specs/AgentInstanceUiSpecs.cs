using Aiko.Pwa.Services;
using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// The agent-instance screens: the settings page edits display name and environment of every configured
/// instance, and the card's command picker offers those instances and asks the daemon about that instance.
/// </summary>
public sealed class AgentInstanceUiSpecs
{
    [Fact]
    public void The_environment_editor_keeps_the_mask_and_drops_blank_keys()
    {
        var editor = AgentEnvironmentEditor.Load(
            new Dictionary<string, string>
            {
                ["ANTHROPIC_AUTH_TOKEN"] = "***",
                ["ANTHROPIC_MODEL"] = "deepseek-chat"
            },
            ["ANTHROPIC_AUTH_TOKEN"]);

        Assert.Equal(2, editor.Entries.Count);
        Assert.Equal("***", editor.Entries[0].Value);
        Assert.True(editor.Entries[0].Secret);
        Assert.False(editor.Entries[1].Secret);

        editor.Entries[0].Value = "new-secret";
        var added = editor.Add(secret: false);
        added.Key = "EXTRA";
        added.Value = "1";
        var secret = editor.Add(secret: true);
        secret.Key = "NEW_TOKEN";
        secret.Value = "new";
        var blank = editor.Add(secret: true);
        blank.Key = " ";

        var environment = editor.ToEnvironment()!;

        Assert.Equal("new-secret", environment["ANTHROPIC_AUTH_TOKEN"]);
        Assert.Equal("deepseek-chat", environment["ANTHROPIC_MODEL"]);
        Assert.Equal("1", environment["EXTRA"]);
        Assert.Equal("new", environment["NEW_TOKEN"]);
        Assert.DoesNotContain(
            environment.Keys,
            key => string.IsNullOrWhiteSpace(key));
        Assert.Contains("ANTHROPIC_AUTH_TOKEN", editor.SecretKeys());
        Assert.Contains("NEW_TOKEN", editor.SecretKeys());
        Assert.DoesNotContain("EXTRA", editor.SecretKeys());
        Assert.DoesNotContain(" ", editor.SecretKeys());

        editor.Remove(blank);
        editor.Remove(editor.Entries[^1]);
        Assert.Equal(3, editor.Entries.Count);
        Assert.Null(AgentEnvironmentEditor.Load(null).ToEnvironment());
    }

    [Fact]
    public void An_environment_name_must_be_unique_across_public_and_secret_rows()
    {
        var editor = AgentEnvironmentEditor.Load(new Dictionary<string, string> { ["FLAG"] = "base" }, []);
        var duplicate = editor.Add(secret: true);
        duplicate.Key = " flag ";
        duplicate.Value = "replacement";
        var missing = editor.Add();
        missing.Value = "unattached";
        editor.Add();

        var errors = editor.ValidateNames();

        Assert.Equal(3, errors.Count);
        Assert.Equal(AgentEnvironmentNameError.Duplicate, errors[editor.Entries[0]]);
        Assert.Equal(AgentEnvironmentNameError.Duplicate, errors[duplicate]);
        Assert.Equal(AgentEnvironmentNameError.Missing, errors[missing]);
        duplicate.Key = "SECOND_FLAG";
        missing.Key = "THIRD_FLAG";
        Assert.Empty(editor.ValidateNames());
    }

    [Fact]
    public void The_environment_editor_uses_the_name_rule_without_a_list()
    {
        var editor = AgentEnvironmentEditor.Load(new Dictionary<string, string>
        {
            ["ANTHROPIC_AUTH_TOKEN"] = "***",
            ["ANTHROPIC_BASE_URL"] = "https://api.deepseek.com/anthropic",
            ["ANTHROPIC_MODEL"] = "deepseek-flash[1m]"
        });

        Assert.True(editor.Entries[0].Secret);
        Assert.False(editor.Entries[1].Secret);
        Assert.False(editor.Entries[2].Secret);
        Assert.Equal(["ANTHROPIC_AUTH_TOKEN"], editor.SecretKeys());
    }

    [Fact]
    public void An_explicit_empty_secret_list_makes_every_key_public()
    {
        var editor = AgentEnvironmentEditor.Load(
            new Dictionary<string, string>
            {
                ["ANTHROPIC_AUTH_TOKEN"] = "value",
                ["ANTHROPIC_MODEL"] = "deepseek-flash[1m]"
            },
            []);

        Assert.False(editor.Entries[0].Secret);
        Assert.False(editor.Entries[1].Secret);
        Assert.Empty(editor.SecretKeys());
    }

    [Fact]
    public void The_agents_screens_edit_instances_and_their_environment()
    {
        var root = FindRepositoryRoot();
        var editor = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "AgentInstances.razor"));
        var installation = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "AgentsPage.razor"));
        var launchMode = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "AgentLaunchModePanel.razor"));
        var daemon = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "DaemonPage.razor"));
        var project = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "ProjectAgentsPage.razor"));
        var environmentRow = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "AgentEnvironmentRow.razor"));

        // The shared editor is the only place the form lives: a compact list on the left, the chosen
        // instance's form beside it. It edits display name, priority, the transport, the ACP executable
        // and the split environment, and it adds another instance of an adapter.
        Assert.Contains("aiko-agents", editor, StringComparison.Ordinal);
        Assert.Contains("aiko-agent__open", editor, StringComparison.Ordinal);
        Assert.Contains("AgentInstancesChoose", editor, StringComparison.Ordinal);
        Assert.Contains("AgentEnvironmentEditor.Load", editor, StringComparison.Ordinal);
        Assert.Contains("<NavigationLock ConfirmExternalNavigation=\"@HasUnsavedEdits\"", editor, StringComparison.Ordinal);
        Assert.Contains("context.PreventNavigation()", editor, StringComparison.Ordinal);
        Assert.Contains("editor.MarkSaved(savedFields, savedEnvironment)", editor, StringComparison.Ordinal);
        Assert.Contains("AgentEnvironmentRow", editor, StringComparison.Ordinal);
        Assert.Contains("AgentEnvVariables", editor, StringComparison.Ordinal);
        Assert.Contains("AgentEnvSecrets", editor, StringComparison.Ordinal);
        Assert.Contains("MakeSecret", editor, StringComparison.Ordinal);
        Assert.Contains("MakeVariable", editor, StringComparison.Ordinal);
        Assert.Contains("SecretKeys", editor, StringComparison.Ordinal);
        Assert.Contains("AgentEnvMakeSecret", environmentRow, StringComparison.Ordinal);
        Assert.Contains("AgentEnvMakeVariable", environmentRow, StringComparison.Ordinal);
        Assert.Contains("IsSecret ? \"password\" : \"text\"", environmentRow, StringComparison.Ordinal);
        Assert.Contains("AgentConfig.SecretSentinel ? Loc.Get(\"AgentSecretStored\")", environmentRow, StringComparison.Ordinal);
        Assert.Contains("AgentEnvironmentHint", editor, StringComparison.Ordinal);
        Assert.Contains("AgentInstanceAdd", editor, StringComparison.Ordinal);
        Assert.Contains("AddInstanceAsync", editor, StringComparison.Ordinal);
        Assert.Contains("AgentSourceProject", editor, StringComparison.Ordinal);
        Assert.Contains("AgentResetToGlobal", editor, StringComparison.Ordinal);
        Assert.Contains("AgentResetToAdapter", editor, StringComparison.Ordinal);

        // The installation screen owns the launch mode and the global list; the daemon keeps the bridges.
        Assert.Contains("@page \"/agents\"", installation, StringComparison.Ordinal);
        Assert.Contains("State.UserAgentConfigs", installation, StringComparison.Ordinal);
        Assert.Contains("<AgentLaunchModePanel", installation, StringComparison.Ordinal);
        Assert.DoesNotContain("<AgentBridges", installation, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"/daemon\"", installation, StringComparison.Ordinal);
        Assert.Contains("api/v1/settings/user", launchMode, StringComparison.Ordinal);
        Assert.Contains("SaveUserLaunchModeAsync", launchMode, StringComparison.Ordinal);
        Assert.Contains("<AgentBridges", daemon, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveUserLaunchModeAsync", daemon, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"/agents\"", daemon, StringComparison.Ordinal);

        // The project screen owns the effective list and passes the project's own save and delete
        // delegates; the rail is the only way between the screens.
        Assert.Contains("@page \"/p/{ProjectId}/agents\"", project, StringComparison.Ordinal);
        Assert.Contains("State.AgentConfigs", project, StringComparison.Ordinal);
        Assert.Contains("DeleteProjectAgentConfigAsync", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"/agents\"", project, StringComparison.Ordinal);
        Assert.DoesNotContain("SettingsHref", project, StringComparison.Ordinal);

        // Settings carries no second editor and no second link: the project's rail item leads there.
        var settings = File.ReadAllText(Path.Combine(
            root, "src", "Aiko.Pwa", "Pages", "ProjectSettingsPage.razor"));
        Assert.DoesNotContain("AgentsHref", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("AgentEnvironmentEditor.Load", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("AddInstanceAsync", settings, StringComparison.Ordinal);

        // Both screens are reachable from the rail.
        var rail = File.ReadAllText(Path.Combine(root, "src", "Aiko.Pwa", "Layout", "MainLayout.razor"));
        Assert.Contains("Href=\"/agents\"", rail, StringComparison.Ordinal);
        Assert.Contains("SectionHref(open.Handle, \"agents\")", rail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_card_command_picker_offers_instances_and_asks_about_one()
    {
        var text = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "Aiko.Pwa", "Pages", "CardInspector.razor"));

        Assert.Contains("State.AgentConfigs.Count > 0", text, StringComparison.Ordinal);
        Assert.Contains("RequestedAgentId: _commandAgent", text, StringComparison.Ordinal);
        Assert.DoesNotContain("RequestedAgentAdapterId: _commandAgent", text, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(AgentInstanceUiSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
