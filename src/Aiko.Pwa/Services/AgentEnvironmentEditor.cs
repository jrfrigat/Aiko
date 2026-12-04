using Aiko.Application.Agents;

namespace Aiko.Pwa.Services;

/// <summary>
/// The environment variables of one configured agent instance as the settings screen edits them. The
/// entries are split into public variables and secrets: a secret arrives masked, and leaving the mask in
/// place keeps the stored value. A configuration without an explicit list is classified by key name.
/// </summary>
public sealed class AgentEnvironmentEditor
{
    private readonly List<AgentEnvironmentEntry> entries = [];

    public IReadOnlyList<AgentEnvironmentEntry> Entries => entries;

    public static AgentEnvironmentEditor Load(
        IReadOnlyDictionary<string, string>? environment,
        IReadOnlyList<string>? secretKeys = null)
    {
        var editor = new AgentEnvironmentEditor();
        if (environment is null)
        {
            return editor;
        }

        var configuredSecrets = secretKeys is null
            ? null
            : new HashSet<string>(secretKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in environment)
        {
            editor.entries.Add(new AgentEnvironmentEntry
            {
                Key = pair.Key,
                Value = pair.Value,
                Secret = configuredSecrets is null
                    ? AgentSecretMasking.IsSecretKey(pair.Key)
                    : configuredSecrets.Contains(pair.Key)
            });
        }

        return editor;
    }

    public AgentEnvironmentEntry Add(bool secret = false)
    {
        var entry = new AgentEnvironmentEntry { Secret = secret };
        entries.Add(entry);
        return entry;
    }

    public void Remove(AgentEnvironmentEntry entry) => entries.Remove(entry);

    internal IReadOnlyDictionary<AgentEnvironmentEntry, AgentEnvironmentNameError> ValidateNames()
    {
        var errors = new Dictionary<AgentEnvironmentEntry, AgentEnvironmentNameError>();
        var names = new Dictionary<string, AgentEnvironmentEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var name = entry.Key.Trim();
            if (name.Length == 0)
            {
                if (entry.Value.Length != 0)
                {
                    errors[entry] = AgentEnvironmentNameError.Missing;
                }
            }
            else if (!names.TryAdd(name, entry))
            {
                errors[names[name]] = AgentEnvironmentNameError.Duplicate;
                errors[entry] = AgentEnvironmentNameError.Duplicate;
            }
        }

        return errors;
    }

    /// <summary>The variables to save: blank keys are dropped, and no rows at all means no section.</summary>
    public IReadOnlyDictionary<string, string>? ToEnvironment()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.Key))
            {
                values[entry.Key.Trim()] = entry.Value;
            }
        }

        return values.Count == 0 ? null : values;
    }

    /// <summary>The keys the person marked as secrets, which the API stores beside the environment.</summary>
    public IReadOnlyList<string> SecretKeys() =>
    [
        .. entries
            .Where(entry => entry.Secret && !string.IsNullOrWhiteSpace(entry.Key))
            .Select(entry => entry.Key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];
}

internal enum AgentEnvironmentNameError
{
    Missing,
    Duplicate,
}

/// <summary>One key/value row of <see cref="AgentEnvironmentEditor"/>.</summary>
public sealed class AgentEnvironmentEntry
{
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    /// <summary>Whether the value is a secret and therefore masked in every answer.</summary>
    public bool Secret { get; set; }
}
