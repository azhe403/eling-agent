using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>
/// The auto-allow rules shared with the dashboard: which operations each provider
/// may be granted, which connections take agent writes, and which requests are destructive.
/// </summary>
public class ApprovalRulesTests
{
    [Fact]
    public void RedisDevelopment_OffersOnlyEnabledOperations()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Local Redis",
            Provider = "Redis",
            Environment = "Development",
            AllowRedisSet = true,
            AllowRedisExpire = false,
            AllowRedisDelete = true,
        };

        var actual = ApprovalRules.PermittedOperations(connection);

        Assert.Equal(["redis.set", "redis.delete"], actual);
    }

    [Fact]
    public void Production_OffersNothing()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Prod Redis",
            Provider = "Redis",
            Environment = "Production",
            AllowRedisSet = true,
            AllowRedisExpire = true,
            AllowRedisDelete = true,
        };

        Assert.Empty(ApprovalRules.PermittedOperations(connection));
    }

    [Fact]
    public void ReadOnly_OffersNothing_EvenWithFlagsOn()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Local Redis",
            Provider = "Redis",
            Environment = "Development",
            ReadOnly = true,
            AllowRedisSet = true,
        };

        Assert.Empty(ApprovalRules.PermittedOperations(connection));
    }

    [Fact]
    public void SqlDevelopment_OffersInsertUpdateAndDdl_NeverDeleteOrDrop()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Orders",
            Provider = "PostgreSql",
            Environment = "Development",
            AllowAgentInsert = true,
            AllowAgentUpdate = true,
            AllowAgentDelete = true,
            AllowAgentDdl = true,
            AllowAgentDrop = true,
        };

        Assert.Equal(["db.insert", "db.update", "db.ddl"], ApprovalRules.PermittedOperations(connection));
    }

    [Fact]
    public void RabbitMq_OffersPublishOnly_NeverConsume()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Broker",
            Provider = "RabbitMq",
            Environment = "Development",
            AllowRabbitMqPublish = true,
            AllowRabbitMqConsume = true,
        };

        Assert.Equal(["rmq.publish"], ApprovalRules.PermittedOperations(connection));
    }

    [Fact]
    public void Elasticsearch_OffersNothing_AndHasNoWriteOperations()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Search",
            Provider = "Elasticsearch",
            Environment = "Development",
        };

        Assert.Empty(ApprovalRules.PermittedOperations(connection));
        Assert.False(ApprovalRules.HasAgentWriteOperations(connection));
    }

    [Fact]
    public void Mongo_OffersEveryPermittedWrite()
    {
        var connection = new ApprovalConnectionDto
        {
            Id = "c1",
            Name = "Docs",
            Provider = "MongoDb",
            Environment = "Development",
            AllowAgentInsert = true,
            AllowAgentUpdate = true,
            AllowAgentDelete = true,
        };

        Assert.Equal(["mongo.insert", "mongo.update", "mongo.delete"], ApprovalRules.PermittedOperations(connection));
        Assert.True(ApprovalRules.HasAgentWriteOperations(connection));
    }

    [Fact]
    public void SqlRedisAndRabbitMq_HaveAgentWriteOperations()
    {
        Assert.True(ApprovalRules.HasAgentWriteOperations(new ApprovalConnectionDto { Provider = "MySql" }));
        Assert.True(ApprovalRules.HasAgentWriteOperations(new ApprovalConnectionDto { Provider = "Redis" }));
        Assert.True(ApprovalRules.HasAgentWriteOperations(new ApprovalConnectionDto { Provider = "RabbitMq" }));
    }

    [Theory]
    [InlineData("redis.delete", true)]
    [InlineData("db.delete", true)]
    [InlineData("mongo.delete", true)]
    [InlineData("rmq.consume", true)]
    [InlineData("redis.set", false)]
    [InlineData("db.insert", false)]
    [InlineData("rmq.publish", false)]
    public void Deletes_Consumes_AreDestructive_OthersAreNot(string operation, bool expected)
    {
        Assert.Equal(expected, ApprovalRules.IsDestructive(operation, null));
    }

    [Fact]
    public void Ddl_IsDestructiveUnlessThePayloadSaysItDropsNothing()
    {
        Assert.False(ApprovalRules.IsDestructive("db.ddl", ApprovalPayloadReader.ReadObject("{\"destructive\":false}")));
        Assert.True(ApprovalRules.IsDestructive("db.ddl", ApprovalPayloadReader.ReadObject("{\"destructive\":true}")));
        Assert.True(ApprovalRules.IsDestructive("db.ddl", ApprovalPayloadReader.ReadObject("{}")));
        Assert.True(ApprovalRules.IsDestructive("db.ddl", ApprovalPayloadReader.ReadObject("not json")));
    }

    [Fact]
    public void Request_CardReadsDestructiveFromItsOwnPayload()
    {
        var ddl = new ApprovalRequestDto { Operation = "db.ddl", Payload = "{\"destructive\":false}" };
        var delete = new ApprovalRequestDto { Operation = "db.delete", Payload = "{}" };

        Assert.False(ddl.IsDestructive);
        Assert.Equal("#1f1414", delete.CardBackground);
        Assert.True(delete.IsDestructive);
    }
}
