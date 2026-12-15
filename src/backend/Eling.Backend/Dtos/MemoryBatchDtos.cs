namespace Eling.Backend.Dtos;

/// <summary>
/// Per-id batch shapes for the memory_get / memory_delete MCP tools.
/// A call with only 'id' fills the envelope's Single field; a call with
/// 'ids' fills Batch, with one entry per supplied id (input order).
/// </summary>
public record MemoryGetItem(
    string Id,
    bool Found,
    ScopedMemoryDto? Memory,
    string? Error);

public record MemoryBatchGetResponse(
    IReadOnlyList<MemoryGetItem> Results,
    IReadOnlyCollection<string> NotFound,
    IReadOnlyCollection<string> Errors);

public record MemoryGetResult(
    ScopedMemoryDto? Single,
    MemoryBatchGetResponse? Batch);

public record MemoryDeleteItem(
    string Id,
    bool Deleted,
    string? Scope,
    string? Error);

public record MemoryBatchDeleteResponse(
    IReadOnlyList<MemoryDeleteItem> Results,
    IReadOnlyCollection<string> Deleted,
    IReadOnlyCollection<string> NotDeleted,
    bool IndexRebuilt);

public record MemoryDeleteResult(
    bool Single,
    MemoryBatchDeleteResponse? Batch);
