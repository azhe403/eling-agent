using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>The payload fields a pending approval card shows, and how a payload that is not an object falls back.</summary>
public class ApprovalPayloadReaderTests
{
    [Fact]
    public void RedisPayload_ShowsItsKnownFieldsInTheDashboardOrder()
    {
        var fields = ApprovalPayloadReader.ReadObject(
            "{\"key\":\"user:1\",\"database\":3,\"ttlSeconds\":60,\"persist\":false,\"valuePreview\":\"abc\"}");

        var rows = ApprovalPayloadReader.Rows(fields);

        Assert.Equal(["Key", "Database", "TTL", "Persist", "Value"], rows.Select(row => row.Label));
        Assert.Equal(["user:1", "3", "60s", "no", "abc"], rows.Select(row => row.Value));
    }

    [Fact]
    public void SqlPayload_ReturnsTheStatementAndItsLimits()
    {
        var fields = ApprovalPayloadReader.ReadObject(
            "{\"verb\":\"UPDATE\",\"sql\":\"UPDATE t SET a = 1\",\"maxAffectedRows\":10,\"identity\":\"agent\"}");

        Assert.Equal("UPDATE t SET a = 1", ApprovalPayloadReader.Sql(fields));
        Assert.Equal(["Verb", "Row limit", "Identity"], ApprovalPayloadReader.Rows(fields).Select(row => row.Label));
    }

    [Fact]
    public void RabbitMqPayload_ShowsVhostTargetAndCount()
    {
        var fields = ApprovalPayloadReader.ReadObject("{\"vhost\":\"/\",\"target\":\"orders\",\"count\":5}");

        var rows = ApprovalPayloadReader.Rows(fields);

        Assert.Equal(["Vhost", "Target", "Count"], rows.Select(row => row.Label));
        Assert.Equal(["/", "orders", "5"], rows.Select(row => row.Value));
    }

    [Fact]
    public void MistypedFields_AreSkipped()
    {
        var fields = ApprovalPayloadReader.ReadObject(
            "{\"key\":5,\"ttlSeconds\":\"60\",\"persist\":\"yes\",\"sql\":\"\"}");

        Assert.Empty(ApprovalPayloadReader.Rows(fields));
        Assert.Null(ApprovalPayloadReader.Sql(fields));
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("plain text")]
    [InlineData("")]
    public void NotAnObject_ReadsNothing_SoTheCardShowsTheRawText(string text)
    {
        var fields = ApprovalPayloadReader.ReadObject(text);

        Assert.Null(fields);
        Assert.Empty(ApprovalPayloadReader.Rows(fields));
        Assert.Null(ApprovalPayloadReader.Sql(fields));
        Assert.True(new ApprovalRequestDto { Payload = text }.ShowRawPayload);
    }
}
