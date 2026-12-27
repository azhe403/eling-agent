namespace Eling.Core.Memory;

/// <summary>The scope's full listing and its active subset, read from one pass over the stores.</summary>
public sealed record ScopedMemoryListing
{
    public required IReadOnlyCollection<ScopedMemory> All { get; init; }
    public required IReadOnlyCollection<ScopedMemory> Active { get; init; }
}
