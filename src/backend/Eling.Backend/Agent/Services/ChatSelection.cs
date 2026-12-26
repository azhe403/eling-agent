namespace Eling.Backend.Agent.Services;

/// <summary>What a chat remembers about its provider. Without a provider it uses the default one.</summary>
public sealed record ChatSelection(
    LlmProviderId? ProviderId,
    LlmProviderKind? Kind,
    string? Model);
