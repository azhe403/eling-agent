namespace Eling.Backend.Apiker;

/// <summary>A module whose non-delete agent requests are let through until <see cref="ExpiresAt"/>.</summary>
public sealed record ApikerAutoAllow(
    string ModuleId,
    DateTimeOffset ExpiresAt);