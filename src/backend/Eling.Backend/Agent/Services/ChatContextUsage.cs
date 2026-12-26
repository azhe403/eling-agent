namespace Eling.Backend.Agent.Services;

/// <summary>
/// The tokens of the last request and its answer, as the provider counted them. They belong to one
/// provider and model, because every model counts differently.
/// </summary>
public sealed record ChatContextUsage(
    long UsedTokens,
    string ProviderId,
    string? Model);
