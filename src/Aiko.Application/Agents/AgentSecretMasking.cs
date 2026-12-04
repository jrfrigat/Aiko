namespace Aiko.Application.Agents;

/// <summary>
/// The two sides of a configuration that crosses the HTTP boundary: secret environment values are masked
/// on the way out, public ones are returned as stored, and the sentinel a caller sends back keeps the
/// value already stored for that layer.
/// </summary>
public static class AgentSecretMasking
{
    private static readonly string[] SecretMarkers =
    [
        "TOKEN",
        "SECRET",
        "PASSWORD",
        "CREDENTIAL"
    ];

    /// <summary>
    /// Whether a key names a secret when its configuration states no explicit list. A key that names a
    /// token, secret, password or credential is private; so is a key that ends in <c>_KEY</c>. Everything
    /// else - a base URL, a model, an effort level - is a public variable.
    /// </summary>
    public static bool IsSecretKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var normalized = key.Trim();
        if (SecretMarkers.Any(marker => normalized.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (HasAuthMarker(normalized))
        {
            return true;
        }

        return normalized.Equals("KEY", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("_KEY_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The keys the name rule classifies as secret, in a stable order.</summary>
    public static IReadOnlyList<string> DefaultSecretKeys(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return
        [
            .. keys
                .Where(IsSecretKey)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>Masks the secret values of one effective configuration; public values stay visible.</summary>
    public static EffectiveAgentConfig Mask(EffectiveAgentConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config with
        {
            Acp = MaskAcp(config.Acp),
            Sdk = MaskSdk(config.Sdk)
        };
    }

    /// <summary>Masks the secret values of a list of effective configurations.</summary>
    public static IReadOnlyList<EffectiveAgentConfig> Mask(
        IReadOnlyList<EffectiveAgentConfig> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        return [.. configs.Select(Mask)];
    }

    /// <summary>
    /// Replaces every sentinel in the incoming document with the value stored in the same layer, so a
    /// masked value a caller sends back does not erase the secret behind it. A sentinel under a public key
    /// is kept literally: reclassifying a secret as a variable must not publish the stored value.
    /// </summary>
    public static AgentConfig KeepStoredValues(AgentConfig? stored, AgentConfig incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        return incoming with
        {
            Acp = KeepStoredAcp(stored?.Acp, incoming.Acp),
            Sdk = KeepStoredSdk(stored?.Sdk, incoming.Sdk)
        };
    }

    private static AgentAcpConfig? MaskAcp(AgentAcpConfig? acp) =>
        acp is null ? null : acp with { Environment = MaskValues(acp.Environment, acp.SecretKeys) };

    private static AgentSdkConfig? MaskSdk(AgentSdkConfig? sdk) =>
        sdk is null ? null : sdk with { Environment = MaskValues(sdk.Environment, sdk.SecretKeys) };

    private static AgentAcpConfig? KeepStoredAcp(AgentAcpConfig? stored, AgentAcpConfig? incoming) =>
        incoming is null
            ? null
            : incoming with
            {
                Environment = KeepStoredEnvironment(
                    stored?.Environment,
                    incoming.Environment,
                    incoming.SecretKeys)
            };

    private static AgentSdkConfig? KeepStoredSdk(AgentSdkConfig? stored, AgentSdkConfig? incoming) =>
        incoming is null
            ? null
            : incoming with
            {
                Environment = KeepStoredEnvironment(
                    stored?.Environment,
                    incoming.Environment,
                    incoming.SecretKeys)
            };

    private static IReadOnlyDictionary<string, string>? MaskValues(
        IReadOnlyDictionary<string, string>? values,
        IReadOnlyList<string>? secretKeys)
    {
        if (values is null)
        {
            return null;
        }

        var secrets = secretKeys is null
            ? null
            : new HashSet<string>(secretKeys, StringComparer.OrdinalIgnoreCase);
        return values.ToDictionary(
            pair => pair.Key,
            pair => secrets is null
                ? (IsSecretKey(pair.Key) ? AgentConfig.SecretSentinel : pair.Value)
                : (secrets.Contains(pair.Key) ? AgentConfig.SecretSentinel : pair.Value),
            StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, string>? KeepStoredEnvironment(
        IReadOnlyDictionary<string, string>? stored,
        IReadOnlyDictionary<string, string>? incoming,
        IReadOnlyList<string>? secretKeys)
    {
        if (incoming is null)
        {
            return null;
        }

        var secrets = secretKeys is null
            ? null
            : new HashSet<string>(secretKeys, StringComparer.OrdinalIgnoreCase);
        var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in incoming)
        {
            if (StringComparer.Ordinal.Equals(pair.Value, AgentConfig.SecretSentinel))
            {
                var isSecret = secrets is null
                    ? IsSecretKey(pair.Key)
                    : secrets.Contains(pair.Key);
                if (isSecret)
                {
                    if (stored is not null && stored.TryGetValue(pair.Key, out var value))
                    {
                        kept[pair.Key] = value;
                    }

                    continue;
                }
            }

            kept[pair.Key] = pair.Value;
        }

        return kept;
    }

    private static bool HasAuthMarker(string key) =>
        key.Equals("AUTH", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("AUTH_", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("_AUTH", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("_AUTH_", StringComparison.OrdinalIgnoreCase);
}
