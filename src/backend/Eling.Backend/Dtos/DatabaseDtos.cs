using Eling.Core.Database;

namespace Eling.Backend.Dtos;

public sealed record DatabaseConnectionView(
    string Id,
    string Name,
    DatabaseProvider Provider,
    DatabaseEnvironment Environment,
    bool HasConnectionString,
    bool AllowAgentMutations,
    bool RequireApprovalForMutations,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastConnectedAt,
    DatabaseConnectionDetails? Details = null,
    bool IsServerLevel = false,
    bool AllowRedisSet = false,
    bool AllowRedisExpire = false,
    bool AllowRedisDelete = false,
    string? Group = null,
    bool ReadOnly = false,
    bool AllowAgentInsert = false,
    bool AllowAgentUpdate = false,
    bool AllowAgentDelete = false,
    bool AllowAgentDdl = false);

/// <summary>
/// The stored connection read back into fields, so the dashboard can pre-fill
/// its form. It carries no password: the credential never leaves the backend.
/// </summary>
public sealed record DatabaseConnectionDetails(
    string? Host,
    int? Port,
    string? Database,
    string? Username,
    string? FilePath);

public sealed record CreateDatabaseConnectionRequest(
    string Name,
    DatabaseProvider Provider,
    string? ConnectionString,
    DatabaseEnvironment Environment,
    bool AllowAgentMutations,
    bool RequireApprovalForMutations,
    bool AllowRedisSet = false,
    bool AllowRedisExpire = false,
    bool AllowRedisDelete = false,
    ManualConnectionFields? Manual = null,
    string? Group = null,
    bool ReadOnly = false,
    bool AllowAgentInsert = false,
    bool AllowAgentUpdate = false,
    bool AllowAgentDelete = false,
    bool AllowAgentDdl = false);

public sealed record UpdateDatabaseConnectionRequest(
    string? Name,
    DatabaseEnvironment? Environment,
    string? ConnectionString,
    bool? AllowAgentMutations,
    bool? RequireApprovalForMutations,
    bool? AllowRedisSet = null,
    bool? AllowRedisExpire = null,
    bool? AllowRedisDelete = null,
    ManualConnectionFields? Manual = null,
    string? Group = null,
    bool? ReadOnly = null,
    bool? AllowAgentInsert = null,
    bool? AllowAgentUpdate = null,
    bool? AllowAgentDelete = null,
    bool? AllowAgentDdl = null);

public sealed record TestDatabaseConnectionRequest(
    string? ConnectionString = null,
    ManualConnectionFields? Manual = null);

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

public sealed record DetectedConnectionDto(
    string SettingsKey,
    string Name,
    string MaskedConnectionString,
    DatabaseProvider? Provider,
    string? RejectionReason,
    string? SourceFile = null);

