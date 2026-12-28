using System.Text.Json;
using Eling.Backend.Approval;
using Eling.Backend.Endpoints;
using Eling.Core.Approval;
using Eling.Core.Database;
using Xunit;

namespace Eling.Backend.Tests.Approval;

/// <summary>
/// The grant rules for RabbitMQ writes and the shared-queue adapter: publish may
/// be auto-allowed where its permission allows, consume is never auto-allowed,
/// Production and read-only refuse, and the queue carries the operation with the
/// target and a capped preview.
/// </summary>
public sealed class RabbitMqApprovalPolicyTests
{
    [Fact]
    public void Publish_Grant_Is_Allowed_When_The_Connection_Permits_Publish()
    {
        var refusal = ToolApprovalEndpoints.GrantRefusal(
            Connection(publish: true), ["rmq.publish"], 5, out var operations);

        Assert.Null(refusal);
        Assert.Equal(["rmq.publish"], operations);
    }

    [Fact]
    public void Publish_Grant_Is_Refused_Without_The_Publish_Permission()
    {
        var refusal = ToolApprovalEndpoints.GrantRefusal(
            Connection(publish: false), ["rmq.publish"], 5, out _);

        Assert.Contains("does not allow 'rmq.publish'", refusal);
    }

    [Fact]
    public void Consume_Grant_Is_Never_Allowed_Even_With_The_Consume_Permission()
    {
        var refusal = ToolApprovalEndpoints.GrantRefusal(
            Connection(publish: true, consume: true), ["rmq.consume"], 5, out _);

        Assert.Equal("a consume is never auto-allowed; approve it once when it asks.", refusal);
    }

    [Fact]
    public void Production_Refuses_Any_RabbitMq_Grant()
    {
        var connection = Connection(publish: true) with { Environment = DatabaseEnvironment.Production };

        var refusal = ToolApprovalEndpoints.GrantRefusal(connection, ["rmq.publish"], 5, out _);

        Assert.Contains("production connection", refusal);
    }

    [Fact]
    public void Read_Only_Refuses_A_Publish_Grant()
    {
        var refusal = ToolApprovalEndpoints.GrantRefusal(
            Connection(publish: true) with { ReadOnly = true }, ["rmq.publish"], 5, out _);

        Assert.Contains("read-only", refusal);
    }

    [Fact]
    public async Task Shared_Gate_Files_A_RabbitMq_Request_With_Target_And_Preview()
    {
        var inner = new CapturingGate(new ToolApprovalOutcome(true));
        var gate = new SharedRabbitMqApprovalGate(inner, TimeProvider.System);

        var outcome = await gate.RequestAsync(new RabbitMqApprovalRequest(
            RabbitMqApprovalOperations.Publish,
            "rmq-1",
            "broker",
            DatabaseEnvironment.Development,
            "/",
            "orders",
            "{\"id\":1}",
            null,
            "fix a stale order"));

        Assert.True(outcome.Approved);
        Assert.Equal(ToolApprovalKind.RabbitMq, inner.Last!.Kind);
        Assert.Equal("rmq.publish", inner.Last.Operation);
        using var payload = JsonDocument.Parse(inner.Last.Payload!);
        Assert.Equal("/", payload.RootElement.GetProperty("vhost").GetString());
        Assert.Equal("orders", payload.RootElement.GetProperty("target").GetString());
        Assert.Equal("{\"id\":1}", payload.RootElement.GetProperty("valuePreview").GetString());

    }

    [Fact]
    public async Task Shared_Gate_Maps_An_Expired_Answer_To_Expired()
    {
        var gate = new SharedRabbitMqApprovalGate(new CapturingGate(new ToolApprovalOutcome(false, Expired: true)), TimeProvider.System);

        var outcome = await gate.RequestAsync(new RabbitMqApprovalRequest(
            RabbitMqApprovalOperations.Consume, "rmq-1", "broker", DatabaseEnvironment.Development, "/", "orders", null, 1, "why"));

        Assert.False(outcome.Approved);
        Assert.True(outcome.Expired);
    }

    private static DatabaseConnection Connection(bool publish, bool consume = false) =>
        DatabaseConnection.Create(
            "broker",
            DatabaseProvider.RabbitMq,
            "http://guest:s3cret@broker.internal:15672/",
            DatabaseEnvironment.Development,
            allowRabbitMqPublish: publish,
            allowRabbitMqConsume: consume) with { Id = "rmq-1" };

    private sealed class CapturingGate(ToolApprovalOutcome answer) : IToolApprovalGate
    {
        public ToolApprovalRequest? Last { get; private set; }

        public Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(answer);
        }
    }
}
