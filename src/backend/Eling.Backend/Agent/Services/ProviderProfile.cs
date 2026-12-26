namespace Eling.Backend.Agent.Services;

/// <summary>One stored provider. It holds the API key, so it never leaves the backend.</summary>
public sealed record ProviderProfile
{
    public LlmProviderId Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public LlmProviderKind Kind { get; init; }

    public bool Enabled { get; init; } = true;

    public string? BaseUrl { get; init; }

    public string? Model { get; init; }

    public string? ApiKey { get; init; }

    public string? ProgramPath { get; init; }

    public IReadOnlyList<string> ModelsCached { get; init; } = [];

    /// <summary>Tokens per model name, where an empty name is the provider's default; null until anything was asked.</summary>
    public IReadOnlyDictionary<string, long>? ContextSizes { get; init; }

    /// <summary>Tokens per model name as the user entered them. They come before <see cref="ContextSizes"/>.</summary>
    public IReadOnlyDictionary<string, long>? ManualContextSizes { get; init; }

    /// <summary>Tokens per model name as a public list has them, for models without a known size; null until it was asked.</summary>
    public IReadOnlyDictionary<string, long>? EstimatedContextSizes { get; init; }

    /// <summary>The version a model name stood for when Claude Code was asked, where an empty name is the default; null until then.</summary>
    public IReadOnlyDictionary<string, string>? ModelLabels { get; init; }

    /// <summary>Models the user does not want to be offered in chats. They still work where they are already chosen.</summary>
    public IReadOnlyList<string>? HiddenModels { get; init; }

    /// <summary>The generated text would contain the key.</summary>
    public override string ToString() => $"{nameof(ProviderProfile)} {Id}";
}
