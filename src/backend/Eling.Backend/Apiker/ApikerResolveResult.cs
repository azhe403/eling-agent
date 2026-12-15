using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>Outcome of resolving a module's source chain: the source that won, or why none did.</summary>
public sealed record ApikerResolveResult(
    ApikerSpecSource? Spec,
    string? Error);
