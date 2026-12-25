namespace Eling.Backend.Dtos;

/// <summary>
/// The outcome of memory_set_status for one id. <see cref="Changed"/> is false
/// when the memory already had the requested status or when <see cref="Error"/>
/// says why nothing happened.
/// </summary>
public sealed record MemoryStatusItem
{
    public required string Id { get; init; }

    public bool Changed { get; init; }

    public string? PreviousStatus { get; init; }

    public string? Status { get; init; }

    public string? Scope { get; init; }

    public string? Error { get; init; }
}
