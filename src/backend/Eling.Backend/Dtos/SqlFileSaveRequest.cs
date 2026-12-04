namespace Eling.Backend.Dtos;

/// <summary>
/// One save request. ExpectedVersion is required on PUT; the dashboard sends
/// the version it last applied so a concurrent edit cannot be lost.
/// </summary>
public sealed record SqlFileSaveRequest(
    string? Name,
    string? Sql,
    string? ConnectionId,
    string? Database,
    int? ExpectedVersion,
    string? Source);
