namespace Eling.Backend.Agent.Ports;

/// <summary>A model a provider lists. <paramref name="ContextSize"/> is in tokens, or null when the provider does not say.</summary>
public sealed record ProviderModel(
    string Id,
    long? ContextSize = null);
