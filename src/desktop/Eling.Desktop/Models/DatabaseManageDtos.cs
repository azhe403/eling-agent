namespace Eling.Desktop.Models;

/// <summary>What a connection test answered.</summary>
public sealed record DatabaseTestDto(
    bool Ok,
    string? Message,
    long LatencyMs);

/// <summary>A connection the backend found in an appsettings file; the string is masked.</summary>
public sealed record DetectedDatabaseDto(
    string SettingsKey,
    string Name,
    string? MaskedConnectionString,
    string? Provider,
    string? RejectionReason,
    string? SourceFile = null);

/// <summary>The outcome of importing one detected key.</summary>
public sealed record DatabaseImportResultDto(
    string SettingsKey,
    string? Name,
    bool Imported,
    string? Reason);

/// <summary>The body that creates or saves a SQL file.</summary>
public sealed record SqlFileChangeDto(
    string Name,
    string Sql,
    string? ConnectionId,
    string? Database,
    int? ExpectedVersion,
    string? Source = null);
