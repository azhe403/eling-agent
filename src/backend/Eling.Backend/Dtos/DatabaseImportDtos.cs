namespace Eling.Backend.Dtos;

public sealed record ImportRequest(string[] SettingsKeys);

public sealed record ImportResultDto(
    string SettingsKey,
    string? ConnectionId,
    string? Name,
    bool Imported,
    string? Reason);
