using System.Text.RegularExpressions;
using Xunit;

namespace Aiko.Mcp.Specs;

/// <summary>
/// The permission catalog is the contract between the relay and the current server: every public REST route
/// and MCP tool must have exactly one row, and a row must not name an operation the server does not expose.
/// </summary>
/// <remarks>
/// The check is deliberately two-way. A route added to the server without a catalog row is a permission that
/// nobody classified; a catalog row without a route is a promise the server cannot keep. The planned relay
/// surface sits outside the checked block, so a future operation can be documented before it exists.
/// </remarks>
public sealed class PermissionCatalogSpecs
{
    [Theory]
    [InlineData("docs/en/team-api-permissions.md")]
    [InlineData("docs/ru/team-api-permissions.md")]
    public void The_catalog_covers_exactly_the_current_operations(string documentPath)
    {
        var root = FindRepositoryRoot();
        var routes = ReadRoutes(root);
        var tools = ReadTools(root);
        var catalog = ReadCurrentBlock(root, documentPath);

        Assert.NotEmpty(routes);
        Assert.NotEmpty(tools);

        var catalogRoutes = Backticked(catalog, "/api/v1")
            .Select(NormalizeRoute)
            .ToHashSet(StringComparer.Ordinal);
        var catalogTools = Backticked(catalog, "aiko_")
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(DescribeMissing(routes, catalogRoutes, "routes", documentPath));
        Assert.Empty(DescribeMissing(catalogRoutes, routes, "catalog routes", documentPath));
        Assert.Empty(DescribeMissing(tools, catalogTools, "MCP tools", documentPath));
        Assert.Empty(DescribeMissing(catalogTools, tools, "catalog MCP tools", documentPath));
    }

    [Fact]
    public void Both_languages_list_the_same_operations()
    {
        var root = FindRepositoryRoot();
        var english = ReadCurrentBlock(root, "docs/en/team-api-permissions.md");
        var russian = ReadCurrentBlock(root, "docs/ru/team-api-permissions.md");

        Assert.Equal(
            Backticked(english, "/api/v1").Select(NormalizeRoute).Order(StringComparer.Ordinal),
            Backticked(russian, "/api/v1").Select(NormalizeRoute).Order(StringComparer.Ordinal));
        Assert.Equal(
            Backticked(english, "aiko_").Order(StringComparer.Ordinal),
            Backticked(russian, "aiko_").Order(StringComparer.Ordinal));
    }

    /// <summary>Every route string the endpoint files register, with placeholders normalised.</summary>
    private static HashSet<string> ReadRoutes(string root)
    {
        var directory = Path.Combine(root, "src", "Aiko.Server", "Endpoints");
        return Directory
            .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .SelectMany(path => Regex.Matches(
                File.ReadAllText(path),
                "\"(/api/v1[^\"]*)\""))
            .Select(match => NormalizeRoute(match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Every MCP tool name the server declares.</summary>
    private static HashSet<string> ReadTools(string root)
    {
        var directory = Path.Combine(root, "src", "Aiko.Server", "Mcp");
        return Directory
            .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .SelectMany(path => Regex.Matches(
                File.ReadAllText(path),
                "McpServerTool\\(Name = \"([a-z0-9_]+)\""))
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The block the catalog marks as current; everything after it is the planned relay surface.</summary>
    private static string ReadCurrentBlock(string root, string documentPath)
    {
        const string start = "<!-- current-operations:start -->";
        const string end = "<!-- current-operations:end -->";
        var text = File.ReadAllText(Path.Combine(root, documentPath));
        var startIndex = text.IndexOf(start, StringComparison.Ordinal);
        var endIndex = text.IndexOf(end, StringComparison.Ordinal);
        Assert.True(
            startIndex >= 0 && endIndex > startIndex,
            $"{documentPath} has no current-operations block.");
        return text[(startIndex + start.Length)..endIndex];
    }

    /// <summary>Backticked tokens in the block that start with the prefix; a row is exactly such a token.</summary>
    private static IEnumerable<string> Backticked(string block, string prefix) =>
        Regex.Matches(block, "`([^`]+)`")
            .Select(match => match.Groups[1].Value)
            .Where(value => value.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Route placeholders are spelling, not identity: `{cardId}` and `{card.Id}` are one route.</summary>
    private static string NormalizeRoute(string route) =>
        Regex.Replace(route, "\\{[^}]+\\}", "{}");

    private static string[] DescribeMissing(
        IEnumerable<string> expected,
        IEnumerable<string> actual,
        string what,
        string documentPath) =>
        expected
            .Except(actual, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(value => $"{what}: {value} ({documentPath})")
            .ToArray();

    /// <summary>Walks up from this assembly to the solution file, as the other specs do.</summary>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(
            Path.GetDirectoryName(typeof(PermissionCatalogSpecs).Assembly.Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aiko.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the Aiko repository root.");
    }
}
