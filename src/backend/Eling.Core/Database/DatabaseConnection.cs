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
    string? Group = null)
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
        string? group = null)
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
            NormalizeGroup(group));
    }

    /// <summary>
    /// A group with no visible name is no group: blank text would otherwise
    /// create an unnamed folder in the tree, distinct from "none".
    /// </summary>
    public static string? NormalizeGroup(string? group) =>
        string.IsNullOrWhiteSpace(group) ? null : group.Trim();
}
