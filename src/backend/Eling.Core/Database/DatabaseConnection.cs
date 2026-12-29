using System;

namespace Eling.Core.Database;

public sealed record DatabaseConnection(
    string Id,
    string Name,
    DatabaseProvider Provider,
    string ConnectionString,
    DatabaseEnvironment Environment,
    bool AllowAgentMutations,
    bool RequireApprovalForMutations,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastConnectedAt,
    bool AllowRedisSet = false,
    bool AllowRedisExpire = false,
    bool AllowRedisDelete = false,
    string? Group = null,
    /// <summary>The database itself refuses writes; no mutation may run on it.</summary>
    bool ReadOnly = false,
    /// <summary>Each write tool is permitted separately; off by default.</summary>
    bool AllowAgentInsert = false,
    bool AllowAgentUpdate = false,
    bool AllowAgentDelete = false,
    /// <summary>CREATE and ALTER; a statement that drops something needs <see cref="AllowAgentDrop"/>.</summary>
    bool AllowAgentDdl = false,
    bool AllowAgentDrop = false,
    /// <summary>Publishing to a RabbitMQ queue or exchange; off by default.</summary>
    bool AllowRabbitMqPublish = false,
    /// <summary>Removing messages from a RabbitMQ queue; off by default, independent of publish.</summary>
    bool AllowRabbitMqConsume = false,
    /// <summary>Elasticsearch only: the index list opens grouped into data-view rows; off by default.</summary>
    bool ShowIndicesAsDataViews = false,
    /// <summary>Elasticsearch only: the hand-written data views the index list shows first.</summary>
    IReadOnlyList<ElasticsearchDataView>? DataViews = null)
{
    public static DatabaseConnection Create(
        string name,
        DatabaseProvider provider,
        string connectionString,
        DatabaseEnvironment environment,
        bool allowAgentMutations = false,
        bool requireApprovalForMutations = true,
        bool allowRedisSet = false,
        bool allowRedisExpire = false,
        bool allowRedisDelete = false,
        DateTimeOffset? createdAt = null,
        string? group = null,
        bool readOnly = false,
        bool allowAgentInsert = false,
        bool allowAgentUpdate = false,
        bool allowAgentDelete = false,
        bool allowAgentDdl = false,
        bool allowAgentDrop = false,
        bool allowRabbitMqPublish = false,
        bool allowRabbitMqConsume = false,
        bool showIndicesAsDataViews = false,
        IReadOnlyList<ElasticsearchDataView>? dataViews = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("name must not be blank.", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("connectionString must not be blank.", nameof(connectionString));
        }

        if (!Enum.IsDefined(provider))
        {
            throw new ArgumentException("provider must be a defined value.", nameof(provider));
        }

        if (!Enum.IsDefined(environment))
        {
            throw new ArgumentException("environment must be a defined value.", nameof(environment));
        }

        var id = System.Ulid.NewUlid().ToString().ToLowerInvariant();

        return new DatabaseConnection(
            id,
            name,
            provider,
            connectionString,
            environment,
            allowAgentMutations,
            requireApprovalForMutations,
            createdAt ?? DateTimeOffset.UtcNow,
            null,
            allowRedisSet,
            allowRedisExpire,
            allowRedisDelete,
            NormalizeGroup(group),
            readOnly,
            allowAgentInsert,
            allowAgentUpdate,
            allowAgentDelete,
            allowAgentDdl,
            allowAgentDrop,
            allowRabbitMqPublish,
            allowRabbitMqConsume,
            showIndicesAsDataViews && provider == DatabaseProvider.Elasticsearch,
            provider == DatabaseProvider.Elasticsearch ? ElasticsearchDataViewRules.NormalizeAll(dataViews) : []);
    }

    /// <summary>
    /// A group with no visible name is no group: blank text would otherwise
    /// create an unnamed folder in the tree, distinct from "none".
    /// </summary>
    public static string? NormalizeGroup(string? group) =>
        string.IsNullOrWhiteSpace(group) ? null : group.Trim();
}
