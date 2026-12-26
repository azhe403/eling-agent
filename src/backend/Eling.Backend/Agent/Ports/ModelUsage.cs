namespace Eling.Backend.Agent.Ports;

/// <summary>What one answer of a model used, as the provider counted it.</summary>
/// <param name="ContextTokens">The request and the answer together.</param>
/// <param name="OutputTokens">The tokens that were written during <paramref name="OutputTime"/>.</param>
/// <param name="OutputTime">From the first to the last part of the answer; zero when it came in one piece.</param>
public sealed record ModelUsage(
    long ContextTokens,
    long OutputTokens = 0,
    TimeSpan OutputTime = default);
