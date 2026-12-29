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
    bool AllowAgentDdl = false,
    bool AllowAgentDrop = false,
    bool AllowRabbitMqPublish = false,
    bool AllowRabbitMqConsume = false,
    bool ShowIndicesAsDataViews = false,
    IReadOnlyList<Eling.Core.Database.ElasticsearchDataView>? DataViews = null);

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
    bool AllowAgentDdl = false,
    bool AllowAgentDrop = false,
    bool AllowRabbitMqPublish = false,
    bool AllowRabbitMqConsume = false,
    bool ShowIndicesAsDataViews = false,
    IReadOnlyList<Eling.Core.Database.ElasticsearchDataView>? DataViews = null);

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
    bool? AllowAgentDdl = null,
    bool? AllowAgentDrop = null,
    bool? AllowRabbitMqPublish = null,
    bool? AllowRabbitMqConsume = null,
    bool? ShowIndicesAsDataViews = null,
    IReadOnlyList<Eling.Core.Database.ElasticsearchDataView>? DataViews = null);

public sealed record TestDatabaseConnectionRequest(
    string? ConnectionString = null,
    ManualConnectionFields? Manual = null);

public sealed record DetectedConnectionDto(
    string SettingsKey,
    string Name,
    string MaskedConnectionString,
    DatabaseProvider? Provider,
    string? RejectionReason,
    string? SourceFile = null);

