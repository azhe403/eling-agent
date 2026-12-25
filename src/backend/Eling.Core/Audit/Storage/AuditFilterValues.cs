namespace Eling.Core.Audit.Storage;

/// <summary>The distinct actors and actions recorded in a time window, each sorted by name.</summary>
public sealed record AuditFilterValues(
    IReadOnlyList<string> Actors,
    IReadOnlyList<string> Actions);
