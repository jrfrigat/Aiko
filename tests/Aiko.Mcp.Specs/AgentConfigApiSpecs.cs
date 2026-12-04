using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Aiko.Mcp.Specs;

/// <summary>
/// The agent-configuration API: every configured instance is listed by its own id, environment values leave
/// the daemon masked, and the sentinel a caller sends back keeps the secret that is stored for that layer.
/// </summary>
public class AgentConfigApiSpecs(AikoServerFixture fixture) : IClassFixture<AikoServerFixture>
{
    [Fact]
    public async Task The_user_list_returns_the_default_and_extra_instances()
    {
        var (http, _, _) = await NewProjectAsync();
        using var owned = http;

        using var put = await http.PutAsJsonAsync(
            "/api/v1/agent-configs/claude-code-deepseek",
            new { adapterId = "claude-code", displayName = "Claude Code (DeepSeek)" });
        put.EnsureSuccessStatusCode();

        using var list = await http.GetAsync("/api/v1/agent-configs");
        list.EnsureSuccessStatusCode();
        var configs = await ReadConfigsAsync(list);

        Assert.Contains("claude-code", configs.Keys);
        Assert.Contains("claude-code-deepseek", configs.Keys);
        Assert.Equal(
            "claude-code",
            configs["claude-code-deepseek"].GetProperty("adapterId").GetString());
    }

    [Fact]
    public async Task The_native_launch_probe_answers_for_the_claude_cli()
    {
        var (http, _, _) = await NewProjectAsync();
        using var owned = http;

        using var response = await http.GetAsync("/api/v1/agents/claude-code/launch-probe");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var probe = document.RootElement;

        Assert.Equal("claude", probe.GetProperty("executable").GetString());
        if (probe.GetProperty("available").GetBoolean())
        {
            Assert.False(string.IsNullOrWhiteSpace(probe.GetProperty("version").GetString()));
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(probe.GetProperty("error").GetString()));
        }
    }

    [Fact]
    public async Task The_project_list_returns_the_default_and_extra_instances()
    {
        var (http, projectId, _) = await NewProjectAsync();
        using var owned = http;

        using var put = await http.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/agent-configs/claude-code-deepseek",
            new { adapterId = "claude-code" });
        put.EnsureSuccessStatusCode();

        using var list = await http.GetAsync($"/api/v1/projects/{projectId}/agent-configs");
        list.EnsureSuccessStatusCode();
        var configs = await ReadConfigsAsync(list);

        Assert.Contains("claude-code", configs.Keys);
        Assert.Contains("claude-code-deepseek", configs.Keys);
    }

    [Fact]
    public async Task A_secret_is_masked_in_the_answer_and_stored()
    {
        var (http, projectId, root) = await NewProjectAsync();
        using var owned = http;

        using var put = await http.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/agent-configs/claude-code-deepseek",
            new
            {
                adapterId = "claude-code",
                acp = new
                {
                    executable = "npx",
                    args = new[] { "-y", "@zed-industries/claude-code-acp" },
                    environment = new Dictionary<string, string>
                    {
                        ["ANTHROPIC_AUTH_TOKEN"] = "secret-value",
                        ["ANTHROPIC_MODEL"] = "deepseek-chat"
                    }
                }
            });
        put.EnsureSuccessStatusCode();
        using var answer = JsonDocument.Parse(await put.Content.ReadAsStringAsync());
        var environment = answer.RootElement.GetProperty("acp").GetProperty("environment");
        Assert.Equal("***", environment.GetProperty("ANTHROPIC_AUTH_TOKEN").GetString());
        Assert.Equal("deepseek-chat", environment.GetProperty("ANTHROPIC_MODEL").GetString());

        var path = Path.Combine(root, ".aiko", "agents", "claude-code-deepseek.json");
        Assert.Contains("secret-value", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_values_are_returned_and_an_explicit_secret_key_is_masked()
    {
        var (http, projectId, _) = await NewProjectAsync();
        using var owned = http;

        using var put = await http.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/agent-configs/claude-code-deepseek",
            new
            {
                adapterId = "claude-code",
                acp = new
                {
                    executable = "npx",
                    environment = new Dictionary<string, string>
                    {
                        ["ANTHROPIC_BASE_URL"] = "https://api.deepseek.com/anthropic",
                        ["ANTHROPIC_MODEL"] = "deepseek-flash[1m]",
                        ["FOO"] = "bar"
                    },
                    secretKeys = new[] { "FOO" }
                }
            });
        put.EnsureSuccessStatusCode();

        using var answer = JsonDocument.Parse(await put.Content.ReadAsStringAsync());
        var acp = answer.RootElement.GetProperty("acp");
        var environment = acp.GetProperty("environment");
        Assert.Equal("https://api.deepseek.com/anthropic", environment.GetProperty("ANTHROPIC_BASE_URL").GetString());
        Assert.Equal("deepseek-flash[1m]", environment.GetProperty("ANTHROPIC_MODEL").GetString());
        Assert.Equal("***", environment.GetProperty("FOO").GetString());
        Assert.Contains(
            "FOO",
            acp.GetProperty("secretKeys").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task A_secret_key_that_is_not_defined_is_refused()
    {
        var (http, projectId, _) = await NewProjectAsync();
        using var owned = http;

        using var refused = await http.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/agent-configs/claude-code-deepseek",
            new
            {
                adapterId = "claude-code",
                acp = new
                {
                    executable = "npx",
                    environment = new Dictionary<string, string> { ["A"] = "1" },
                    secretKeys = new[] { "MISSING" }
                }
            });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_masked_value_sent_back_keeps_the_stored_secret()
    {
        var (http, projectId, root) = await NewProjectAsync();
        using var owned = http;
        var url = $"/api/v1/projects/{projectId}/agent-configs/claude-code-deepseek";

        using var first = await http.PutAsJsonAsync(
            url,
            new
            {
                adapterId = "claude-code",
                acp = new
                {
                    executable = "npx",
                    environment = new Dictionary<string, string>
                    {
                        ["ANTHROPIC_AUTH_TOKEN"] = "secret-value",
                        ["ANTHROPIC_MODEL"] = "deepseek-chat"
                    }
                }
            });
        first.EnsureSuccessStatusCode();

        using var second = await http.PutAsJsonAsync(
            url,
            new
            {
                adapterId = "claude-code",
                acp = new
                {
                    executable = "npx",
                    environment = new Dictionary<string, string>
                    {
                        ["ANTHROPIC_AUTH_TOKEN"] = "***",
                        ["ANTHROPIC_MODEL"] = "deepseek-reasoner"
                    }
                }
            });
        second.EnsureSuccessStatusCode();

        var path = Path.Combine(root, ".aiko", "agents", "claude-code-deepseek.json");
        using var stored = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var environment = stored.RootElement.GetProperty("acp").GetProperty("environment");
        Assert.Equal("secret-value", environment.GetProperty("ANTHROPIC_AUTH_TOKEN").GetString());
        Assert.Equal("deepseek-reasoner", environment.GetProperty("ANTHROPIC_MODEL").GetString());
    }

    [Fact]
    public async Task The_adapter_id_path_edits_its_default_instance()
    {
        var (http, projectId, _) = await NewProjectAsync();
        using var owned = http;

        using var put = await http.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/agent-configs/claude-code",
            new { displayName = "Claude Code" });
        put.EnsureSuccessStatusCode();
        using var answer = JsonDocument.Parse(await put.Content.ReadAsStringAsync());

        Assert.Equal("claude-code", answer.RootElement.GetProperty("id").GetString());
        Assert.Equal("claude-code", answer.RootElement.GetProperty("adapterId").GetString());
    }

    [Fact]
    public async Task An_unknown_instance_is_refused()
    {
        var (http, projectId, _) = await NewProjectAsync();
        using var owned = http;

        using var refused = await http.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/agent-configs/claude-code-ghost",
            new { adapterId = "missing-adapter" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        using var list = await http.GetAsync($"/api/v1/projects/{projectId}/agent-configs");
        list.EnsureSuccessStatusCode();
        var configs = await ReadConfigsAsync(list);
        Assert.DoesNotContain("claude-code-ghost", configs.Keys);
    }

    [Fact]
    public async Task Deleting_the_user_layer_removes_a_named_instance()
    {
        var (http, _, _) = await NewProjectAsync();
        using var owned = http;
        var instanceId = $"claude-code-{Guid.NewGuid():N}";

        using var put = await http.PutAsJsonAsync(
            $"/api/v1/agent-configs/{instanceId}",
            new { adapterId = "claude-code", priority = 5 });
        put.EnsureSuccessStatusCode();

        using var before = await http.GetAsync("/api/v1/agent-configs");
        Assert.Contains(instanceId, (await ReadConfigsAsync(before)).Keys);

        using var deleted = await http.DeleteAsync($"/api/v1/agent-configs/{instanceId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var after = await http.GetAsync("/api/v1/agent-configs");
        Assert.DoesNotContain(instanceId, (await ReadConfigsAsync(after)).Keys);

        using var again = await http.DeleteAsync($"/api/v1/agent-configs/{instanceId}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Deleting_the_project_layer_returns_to_the_user_layer()
    {
        var (http, projectId, _) = await NewProjectAsync();
        using var owned = http;
        var instanceId = $"claude-code-{Guid.NewGuid():N}";
        var projectUrl = $"/api/v1/projects/{projectId}/agent-configs/{instanceId}";
        try
        {
            using var global = await http.PutAsJsonAsync(
                $"/api/v1/agent-configs/{instanceId}",
                new { adapterId = "claude-code", displayName = "Global", priority = 5 });
            global.EnsureSuccessStatusCode();

            using var local = await http.PutAsJsonAsync(
                projectUrl,
                new { adapterId = "claude-code", displayName = "Project", priority = 9 });
            local.EnsureSuccessStatusCode();

            using var overridden = await http.GetAsync($"/api/v1/projects/{projectId}/agent-configs");
            var overriddenConfig = (await ReadConfigsAsync(overridden))[instanceId];
            Assert.Equal("Project", overriddenConfig.GetProperty("displayName").GetString());

            using var deleted = await http.DeleteAsync(projectUrl);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

            using var inherited = await http.GetAsync($"/api/v1/projects/{projectId}/agent-configs");
            var inheritedConfig = (await ReadConfigsAsync(inherited))[instanceId];
            Assert.Equal("Global", inheritedConfig.GetProperty("displayName").GetString());
            Assert.Equal(5, inheritedConfig.GetProperty("priority").GetInt32());

            using var again = await http.DeleteAsync(projectUrl);
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        }
        finally
        {
            using var cleanup = await http.DeleteAsync($"/api/v1/agent-configs/{instanceId}");
        }
    }

    [Fact]
    public async Task Deleting_a_project_configuration_of_an_unknown_project_is_refused()
    {
        var (http, _, _) = await NewProjectAsync();
        using var owned = http;

        using var response = await http.DeleteAsync(
            "/api/v1/projects/no-such-project/agent-configs/claude-code");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<(HttpClient Http, string ProjectId, string Root)> NewProjectAsync()
    {
        var name = $"agent-api-{Guid.NewGuid():N}";
        var root = Path.Combine(fixture.ProjectRoot, name);
        Directory.CreateDirectory(root);
        var http = new HttpClient { BaseAddress = fixture.BaseUrl };
        using var response = await http.PostAsJsonAsync(
            "/api/v1/projects/initialize",
            new { rootPath = root, name });
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (http, document.RootElement.GetProperty("id").GetString()!, root);
    }

    private static async Task<Dictionary<string, JsonElement>> ReadConfigsAsync(
        HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.EnumerateArray().ToDictionary(
            item => item.GetProperty("id").GetString()!,
            item => item.Clone());
    }
}
