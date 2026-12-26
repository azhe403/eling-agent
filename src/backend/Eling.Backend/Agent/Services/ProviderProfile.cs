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

    /// <summary>The generated text would contain the key.</summary>
    public override string ToString() => $"{nameof(ProviderProfile)} {Id}";
}
