namespace Eling.Backend.Agent.Services;

/// <summary>The context sizes known for the models of a provider, in tokens.</summary>
public static class ModelContextSizes
{
    /// <summary>Claude Code marks the models it runs with this size.</summary>
    private const string MillionSuffix = "[1m]";

    /// <param name="profile">The provider.</param>
    /// <param name="model">The model; null is the provider's own default.</param>
    public static long? Find(ProviderProfile profile, string? model)
    {
        if (profile.ManualContextSizes?.TryGetValue(model ?? string.Empty, out var entered) == true)
        {
            return entered;
        }

        if (profile.ContextSizes?.TryGetValue(model ?? string.Empty, out var size) == true)
        {
            return size;
        }

        return profile.Kind == LlmProviderKind.ClaudeCode && model?.EndsWith(MillionSuffix, StringComparison.OrdinalIgnoreCase) == true
            ? 1_000_000
            : null;
    }

    /// <summary>The estimates for the models whose size is not known. A provider may set a lower limit.</summary>
    public static IReadOnlyDictionary<string, long>? DescribeEstimates(ProviderProfile profile) =>
        profile.EstimatedContextSizes?
            .Where(estimate => Find(profile, estimate.Key) is null)
            .ToDictionary(estimate => estimate.Key, estimate => estimate.Value, StringComparer.Ordinal);

    /// <summary>What a client shows beside the models it can offer.</summary>
    public static IReadOnlyDictionary<string, long>? Describe(ProviderProfile profile)
    {
        var sizes = new Dictionary<string, long>(profile.ContextSizes ?? new Dictionary<string, long>(), StringComparer.Ordinal);
        foreach (var model in profile.ModelsCached.Concat(profile.ManualContextSizes?.Keys ?? []))
        {
            if (Find(profile, model) is { } size)
            {
                sizes[model] = size;
            }
        }

        return profile.ContextSizes is null && sizes.Count == 0 ? null : sizes;
    }
}
