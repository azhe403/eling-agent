namespace Eling.Backend.Dtos;

public sealed record DatabaseQueryRequest(
    string Sql,
    int MaxRows = 100,
    string? Database = null,
    bool Refresh = false);

public sealed record DatabaseMutateRequest(
    string Sql,
    int MaxAffectedRows = 1000,
    string? Database = null);

public sealed record DatabaseMutateResponse(
    int AffectedRows,
    bool Truncated);
