using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>Outcome of re-importing a bound spec: the updated binding, or why nothing changed, and how many requests removal dropped.</summary>
public sealed record ApikerRefreshResult(
    ApikerSpecSource? Spec,
    string? Error,
    int Removed = 0);
