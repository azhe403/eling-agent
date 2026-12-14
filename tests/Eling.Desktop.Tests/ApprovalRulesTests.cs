using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>
/// The auto-allow rules shared with the dashboard: only a non-production Redis
/// connection, and only the operations its own flags permit.
/// </summary>
public class ApprovalRulesTests
{
    [Fact]
    public void RedisDevelopment_OffersOnlyEnabledOperations()
    {
        var connection = new ApprovalConnectionDto(
            "c1",
            "Local Redis",
            "Redis",
            "Development",
            AllowRedisSet: true,
            AllowRedisExpire: false,
            AllowRedisDelete: true);

        var actual = ApprovalRules.PermittedOperations(connection);

        Assert.Equal(["redis.set", "redis.delete"], actual);
    }

    [Fact]
    public void Production_OffersNothing()
    {
        var connection = new ApprovalConnectionDto(
            "c1",
            "Prod Redis",
            "Redis",
            "Production",
            AllowRedisSet: true,
            AllowRedisExpire: true,
            AllowRedisDelete: true);

        Assert.Empty(ApprovalRules.PermittedOperations(connection));
    }

    [Fact]
    public void NonRedisConnection_OffersNothing()
    {
        var connection = new ApprovalConnectionDto(
            "c1",
            "Local Postgres",
            "PostgreSql",
            "Development",
            AllowRedisSet: true);

        Assert.Empty(ApprovalRules.PermittedOperations(connection));
    }
}
