using Xunit;

namespace Aiko.Pwa.Specs;

/// <summary>
/// Guards that a global screen does not close the project a person opened.
/// </summary>
/// <remarks>
/// The defect these pin: Dashboard, TemplatesPage and AppSettingsPage each called ClearProjectAsync when
/// they were entered, so the rail lost the current project on the dashboard and on the workflow screen.
/// A global screen reads its own data and has no reason to clear the selection.
/// </remarks>
public sealed class ProjectPersistenceSpecs
{
    [Theory]
    [InlineData("Dashboard.razor", "protected override async Task OnInitializedAsync")]
    [InlineData("TemplatesPage.razor", "protected override async Task OnParametersSetAsync")]
    [InlineData("AppSettingsPage.razor", "protected override async Task OnParametersSetAsync")]
    public void A_global_screen_does_not_close_the_open_project(string page, string entryPoint)
    {
        var source = Read("src", "Aiko.Pwa", "Pages", page);

        Assert.DoesNotContain("ClearProjectAsync", EntryMethod(source, entryPoint), StringComparison.Ordinal);
    }

    [Fact]
    public void Unregistering_the_open_project_still_closes_it()
    {
        var source = Read("src", "Aiko.Pwa", "Pages", "Dashboard.razor");
        var removal = EntryMethod(source, "private async Task RemoveProjectAsync");

        Assert.Contains("State.ReloadProjectsAsync()", removal, StringComparison.Ordinal);
        Assert.Contains("State.SelectedProject is null", removal, StringComparison.Ordinal);
        Assert.Contains("State.ClearProjectAsync()", removal, StringComparison.Ordinal);
    }

    /// <summary>The body of one method, from its declaration to the next member.</summary>
    private static string EntryMethod(string source, string declaration)
    {
        var start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{declaration}' was not found.");

        var rest = source[start..];
        var end = rest.IndexOf("\n    private ", StringComparison.Ordinal);
        return end >= 0 ? rest[..end] : rest;
    }

    private static string Read(params string[] segments) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. segments]))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(ProjectPersistenceSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
