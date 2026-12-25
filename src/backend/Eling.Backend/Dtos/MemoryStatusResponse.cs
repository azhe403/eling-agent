namespace Eling.Backend.Dtos;

/// <summary>
/// Response of memory_set_status: one entry per supplied id, in input order.
/// </summary>
public sealed record MemoryStatusResponse
{
    public required string RequestedStatus { get; init; }

    public int ChangedCount { get; init; }

    public required IReadOnlyList<MemoryStatusItem> Results { get; init; }
}
