using System.Text.Json;
using Aiko.Infrastructure.Agents;
using Capastrum.Acp;
using Capastrum.Acp.ClaudeCode;
using Xunit;

namespace Aiko.Infrastructure.Specs;

public class AgentPermissionPolicySpecs
{
    [Theory]
    [InlineData("dotnet build")]
    [InlineData("git status")]
    [InlineData("cat src/file.cs")]
    public void Commands_inside_the_project_are_allowed(string command)
    {
        var result = AgentPermissionPolicy.Decide(
            Path.Combine(Path.GetTempPath(), "aiko-project"),
            command);

        Assert.True(ReferenceEquals(ConfirmationResult.Allowed, result));
    }

    [Theory]
    [InlineData("cat ../secret.txt")]
    [InlineData("rm -rf /")]
    [InlineData("type C:\\Windows\\win.ini")]
    public void Paths_outside_the_project_are_denied(string command)
    {
        var result = AgentPermissionPolicy.Decide(
            Path.Combine(Path.GetTempPath(), "aiko-project"),
            command);

        Assert.True(ReferenceEquals(ConfirmationResult.Denied, result));
    }

    [Fact]
    public void A_request_without_a_command_is_allowed()
    {
        var result = AgentPermissionPolicy.Decide(
            Path.Combine(Path.GetTempPath(), "aiko-project"),
            null);

        Assert.True(ReferenceEquals(ConfirmationResult.Allowed, result));
    }

    [Theory]
    [InlineData("dotnet build", true)]
    [InlineData("cat src/file.cs", true)]
    [InlineData("cat ../secret.txt", false)]
    [InlineData("type C:\\Windows\\win.ini", false)]
    public void Native_bash_requests_keep_the_same_project_boundary(
        string command,
        bool expected)
    {
        var request = new ClaudeCodePermissionRequest(
            "Bash",
            "tool-1",
            JsonSerializer.SerializeToElement(new { command }),
            null,
            null);

        Assert.Equal(
            expected,
            AgentPermissionPolicy.DecideTool(
                Path.Combine(Path.GetTempPath(), "aiko-project"),
                request));
    }

    [Fact]
    public void Native_tools_without_a_terminal_command_are_allowed()
    {
        var request = new ClaudeCodePermissionRequest(
            "Write",
            "tool-1",
            JsonSerializer.SerializeToElement(new { file_path = "C:\\outside.txt" }),
            null,
            null);

        Assert.True(AgentPermissionPolicy.DecideTool(
            Path.Combine(Path.GetTempPath(), "aiko-project"),
            request));
    }
}
