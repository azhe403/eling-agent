namespace Eling.Backend.Mcp.Tools;

/// <summary>Client-safe projection of one imported spec source.</summary>
public sealed record ApikerSpecProjection(
    string Id,
    string Name,
    int OperationCount,
    bool ScheduleEnabled,
    string? LastStatus,
    DateTimeOffset? NextRunAt);
