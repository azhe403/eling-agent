using System.IO;
using Eling.Backend.Database;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Notifications;
using Xunit;

namespace Eling.Backend.Tests.Mcp;

/// <summary>
/// The rmq_publish and rmq_consume gates at the tool layer: read-only refuses
/// first, the connection permission comes next, bad arguments never reach a
/// person, a denied or expired approval never reaches the broker, and the
/// connection is re-read after the approval. The audit never carries a payload.
/// </summary>
public sealed class RmqToolsTests
{
    private const string Secret = "{\"secret\":\"do-not-log\"}";

    [Fact]
    public async Task Publish_Without_Permission_Is_Denied_Audited_And_Never_Reaches_The_Broker()
    {
        var connection = Connection("rmq-denied", publish: false);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var audit = new RecordingAudit();
        var tool = new RmqPublishTool(new FakeStore(connection), service, approval, audit);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PublishAsync("rmq-denied", Secret, "test", queue: "orders"));

        Assert.Equal(RabbitMqRequirement.PublishNotPermitted, error.Message);
        Assert.Equal(0, service.PublishCalls);
        Assert.Empty(approval.Requests);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(DatabaseAuditActions.RmqPublish, entry.Action);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
    }

    [Fact]
    public async Task Publish_On_A_ReadOnly_Connection_Refuses_First_Without_Asking_Anyone()
    {
        var connection = Connection("rmq-ro", publish: true) with { ReadOnly = true };
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var tool = new RmqPublishTool(new FakeStore(connection), service, approval, new RecordingAudit());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PublishAsync("rmq-ro", "{}", "test", queue: "orders"));

        Assert.Equal("connection is read-only; publish is refused", error.Message);
        Assert.Empty(approval.Requests);
        Assert.Equal(0, service.PublishCalls);
    }

    [Fact]
    public async Task Publish_Needs_Exactly_One_Of_Queue_Or_Exchange_Before_Asking_Anyone()
    {
        var connection = Connection("rmq-both", publish: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var tool = new RmqPublishTool(new FakeStore(connection), service, approval, new RecordingAudit());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            tool.PublishAsync("rmq-both", "{}", "test", queue: "a", exchange: "b"));

        Assert.Empty(approval.Requests);
        Assert.Equal(0, service.PublishCalls);
    }

    [Fact]
    public async Task Publish_Denied_By_A_Person_Never_Reaches_The_Broker_And_Is_Audited()
    {
        var connection = Connection("rmq-deny", publish: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(false, false, false));
        var audit = new RecordingAudit();
        var tool = new RmqPublishTool(new FakeStore(connection), service, approval, audit);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PublishAsync("rmq-deny", Secret, "why", queue: "orders"));

        Assert.Equal("the approval request was denied", error.Message);
        Assert.Equal(0, service.PublishCalls);
        Assert.Equal(AuditOutcome.Denied, Assert.Single(audit.Entries).Outcome);
    }

    [Fact]
    public async Task Publish_Expired_Approval_Says_Nobody_Answered()
    {
        var connection = Connection("rmq-expire", publish: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(false, false, true));
        var tool = new RmqPublishTool(new FakeStore(connection), service, approval, new RecordingAudit());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PublishAsync("rmq-expire", Secret, "why", queue: "orders"));

        Assert.Equal("the approval request expired before anyone answered", error.Message);
        Assert.Equal(0, service.PublishCalls);
    }

    [Fact]
    public async Task Publish_Approved_Asks_With_Target_And_Capped_Preview_And_Audits_Without_The_Payload()
    {
        var connection = Connection("rmq-ok", publish: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var audit = new RecordingAudit();
        var tool = new RmqPublishTool(new FakeStore(connection), service, approval, audit);

        var result = await tool.PublishAsync("rmq-ok", Secret, "fix stale order", vhost: "/", queue: "orders");

        Assert.True(result.Routed);
        Assert.Equal(1, service.PublishCalls);
        var request = Assert.Single(approval.Requests);
        Assert.Equal(RabbitMqApprovalOperations.Publish, request.Operation);
        Assert.Equal("/", request.Vhost);
        Assert.Equal("orders", request.Target);

        Assert.Contains("do-not-log", request.ValuePreview);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(AuditOutcome.Success, entry.Outcome);
        Assert.DoesNotContain("do-not-log", entry.Query ?? string.Empty);
    }

    [Fact]
    public async Task Publish_Connection_Turned_Off_During_The_Wait_Is_Refused_After_Approval()
    {
        var connection = Connection("rmq-race", publish: true);
        var store = new FakeStore(connection);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false))
        {
            BeforeAnswer = () => store.Current = connection with { AllowRabbitMqPublish = false },
        };
        var audit = new RecordingAudit();
        var tool = new RmqPublishTool(store, service, approval, audit);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PublishAsync("rmq-race", "{}", "why", queue: "orders"));

        Assert.Equal(RabbitMqRequirement.PublishNotPermitted, error.Message);
        Assert.Equal(0, service.PublishCalls);
        Assert.Equal(AuditOutcome.Denied, Assert.Single(audit.Entries).Outcome);
    }

    [Fact]
    public async Task Consume_Without_Permission_Is_Denied_Audited_And_Never_Reaches_The_Broker()
    {
        var connection = Connection("rmq-no-consume", publish: true, consume: false);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var audit = new RecordingAudit();
        var tool = new RmqConsumeTool(new FakeStore(connection), service, approval, audit);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.ConsumeAsync("rmq-no-consume", "orders", "why"));

        Assert.Equal(RabbitMqRequirement.ConsumeNotPermitted, error.Message);
        Assert.Empty(service.ConsumeCounts);
        Assert.Empty(approval.Requests);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(DatabaseAuditActions.RmqConsume, entry.Action);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
    }

    [Fact]
    public async Task Consume_Default_Count_Is_One_And_Asks_For_Approval_With_That_Count()
    {
        var connection = Connection("rmq-consume", publish: false, consume: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var audit = new RecordingAudit();
        var tool = new RmqConsumeTool(new FakeStore(connection), service, approval, audit);

        await tool.ConsumeAsync("rmq-consume", "orders", "why");

        Assert.Equal([1], service.ConsumeCounts);
        var request = Assert.Single(approval.Requests);
        Assert.Equal(RabbitMqApprovalOperations.Consume, request.Operation);
        Assert.Equal(1, request.Count);
        Assert.Null(request.ValuePreview);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(DatabaseAuditActions.RmqConsume, entry.Action);
        Assert.Equal(AuditOutcome.Success, entry.Outcome);
        Assert.Equal("//orders", entry.Query);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task Consume_Count_Outside_The_Cap_Is_Refused_Before_Asking_Anyone(int count)
    {
        var connection = Connection("rmq-cap", publish: false, consume: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var tool = new RmqConsumeTool(new FakeStore(connection), service, approval, new RecordingAudit());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            tool.ConsumeAsync("rmq-cap", "orders", "why", count: count));

        Assert.Empty(approval.Requests);
        Assert.Empty(service.ConsumeCounts);
    }

    [Fact]
    public async Task Consume_Denied_By_A_Person_Removes_Nothing()
    {
        var connection = Connection("rmq-consume-deny", publish: false, consume: true);
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(false, false, false));
        var tool = new RmqConsumeTool(new FakeStore(connection), service, approval, new RecordingAudit());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.ConsumeAsync("rmq-consume-deny", "orders", "why"));

        Assert.Equal("the approval request was denied", error.Message);
        Assert.Empty(service.ConsumeCounts);
    }

    [Fact]
    public async Task Consume_On_A_ReadOnly_Connection_Refuses_First()
    {
        var connection = Connection("rmq-consume-ro", publish: false, consume: true) with { ReadOnly = true };
        var service = new RecordingService();
        var approval = new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false));
        var tool = new RmqConsumeTool(new FakeStore(connection), service, approval, new RecordingAudit());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.ConsumeAsync("rmq-consume-ro", "orders", "why"));

        Assert.Equal("connection is read-only; consume is refused", error.Message);
        Assert.Empty(approval.Requests);
    }

    [Fact]
    public async Task Peek_On_Non_RabbitMq_Connection_Is_Refused()
    {
        var connection = DatabaseConnection.Create(
            "cache", DatabaseProvider.Redis, "localhost:6379", DatabaseEnvironment.Development)
            with { Id = "redis-one" };
        var tool = new RmqPeekTool(new FakeStore(connection), new RecordingService(), new RecordingAudit());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PeekAsync("redis-one", "orders"));

        Assert.Equal(RabbitMqRequirement.NotRabbitMq(connection, "rmq_peek"), error.Message);
    }

    [Fact]
    public async Task A_publish_under_a_grant_sends_one_info_notice_with_no_payload_or_credentials()
    {
        var notifier = new RecordingNotifier();
        var tool = new RmqPublishTool(new FakeStore(Connection("rmq-notice", publish: true)), new RecordingService(),
            new FakeApprovalGate(new RabbitMqApprovalOutcome(true, true, false)), new RecordingAudit(), notifier);

        await tool.PublishAsync("rmq-notice", Secret, "fix", vhost: "/", queue: "orders");

        var draft = Assert.Single(notifier.Drafts);
        Assert.Equal("rabbitmq_write", draft.Kind);
        Assert.Equal(NotificationLevel.Info, draft.Level);
        Assert.Null(draft.Link);
        Assert.Null(draft.TargetId);
        Assert.Contains("broker", draft.Message);
        Assert.Contains("vhost /", draft.Message);
        Assert.Contains("queue orders", draft.Message);
        Assert.Contains("routed", draft.Message);
        AssertNoSecret(draft);
    }

    [Fact]
    public async Task A_publish_a_person_approved_sends_no_notice()
    {
        var notifier = new RecordingNotifier();
        var tool = new RmqPublishTool(new FakeStore(Connection("rmq-asked", publish: true)), new RecordingService(),
            new FakeApprovalGate(new RabbitMqApprovalOutcome(true, false, false)), new RecordingAudit(), notifier);

        await tool.PublishAsync("rmq-asked", "{}", "fix", queue: "orders");

        Assert.Empty(notifier.Drafts);
    }

    [Fact]
    public async Task A_failed_publish_under_a_grant_notes_the_failure_and_still_fails_the_call()
    {
        var notifier = new RecordingNotifier();
        var service = new RecordingService { PublishError = new RabbitMqApiException(500, "rabbitmq refused the message") };
        var tool = new RmqPublishTool(new FakeStore(Connection("rmq-fail", publish: true)), service,
            new FakeApprovalGate(new RabbitMqApprovalOutcome(true, true, false)), new RecordingAudit(), notifier);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.PublishAsync("rmq-fail", Secret, "fix", queue: "orders"));

        Assert.Equal("rabbitmq refused the message", error.Message);
        var draft = Assert.Single(notifier.Drafts);
        Assert.Contains("failed", draft.Message);
        AssertNoSecret(draft);
    }

    [Fact]
    public async Task A_notice_that_cannot_be_recorded_does_not_fail_the_publish()
    {
        var tool = new RmqPublishTool(new FakeStore(Connection("rmq-broken-feed", publish: true)), new RecordingService(),
            new FakeApprovalGate(new RabbitMqApprovalOutcome(true, true, false)), new RecordingAudit(), new BrokenNotifier());

        var result = await tool.PublishAsync("rmq-broken-feed", "{}", "fix", queue: "orders");

        Assert.True(result.Routed);
    }

    [Fact]
    public async Task A_consume_under_a_grant_sends_one_notice_naming_the_count()
    {
        var notifier = new RecordingNotifier();
        var tool = new RmqConsumeTool(new FakeStore(Connection("rmq-consume-notice", publish: false, consume: true)),
            new RecordingService(), new FakeApprovalGate(new RabbitMqApprovalOutcome(true, true, false)), new RecordingAudit(), notifier);

        await tool.ConsumeAsync("rmq-consume-notice", "orders", "why", count: 1);

        var draft = Assert.Single(notifier.Drafts);
        Assert.Equal("rabbitmq_write", draft.Kind);
        Assert.Contains("queue orders", draft.Message);
        Assert.Contains("removed 0 message(s)", draft.Message);
        AssertNoSecret(draft);
    }

    private static void AssertNoSecret(NotificationDraft draft)
    {
        var text = $"{draft.Title} {draft.Message}";
        Assert.DoesNotContain("do-not-log", text);
        Assert.DoesNotContain("s3cret", text);
        Assert.DoesNotContain("guest", text);
    }

    private sealed class RecordingNotifier : INotificationPublisher
    {
        public List<NotificationDraft> Drafts { get; } = [];

        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default)
        {
            Drafts.Add(draft);
            return Task.CompletedTask;
        }

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class BrokenNotifier : INotificationPublisher
    {
        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default) =>
            throw new IOException("the notification feed is down");

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static DatabaseConnection Connection(string id, bool publish, bool consume = false) =>

        DatabaseConnection.Create(
            "broker",
            DatabaseProvider.RabbitMq,
            "http://guest:s3cret@broker.internal:15672/",
            DatabaseEnvironment.Development,
            allowRabbitMqPublish: publish,
            allowRabbitMqConsume: consume) with { Id = id };

    private sealed class FakeApprovalGate(RabbitMqApprovalOutcome answer) : IRabbitMqApprovalGate
    {
        public List<RabbitMqApprovalRequest> Requests { get; } = [];

        /// <summary>Runs after the request is filed and before the answer, as a person's wait would.</summary>
        public Action? BeforeAnswer { get; init; }

        public Task<RabbitMqApprovalOutcome> RequestAsync(RabbitMqApprovalRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            BeforeAnswer?.Invoke();
            return Task.FromResult(answer);
        }
    }

    private sealed class RecordingService : IRabbitMqManagementService
    {
        public int PublishCalls { get; private set; }

        /// <summary>When set, the publish calls fail with it, as a broker refusal would.</summary>
        public RabbitMqApiException? PublishError { get; set; }

        public List<int> ConsumeCounts { get; } = [];

        public Task<IReadOnlyList<RabbitMqVhostInfo>> ListVhostsAsync(DatabaseConnection connection, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RabbitMqQueueInfo>> ListQueuesAsync(DatabaseConnection connection, string vhost, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RabbitMqExchangeInfo>> ListExchangesAsync(DatabaseConnection connection, string vhost, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<RabbitMqQueueDetail> InspectQueueAsync(DatabaseConnection connection, string vhost, string queue, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RabbitMqPeekedMessage>> PeekAsync(
            DatabaseConnection connection, string vhost, string queue, int count, int maxPayloadBytes, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RabbitMqPeekedMessage>> ConsumeAsync(
            DatabaseConnection connection, string vhost, string queue, int count, int maxPayloadBytes, CancellationToken ct)
        {
            ConsumeCounts.Add(count);
            return Task.FromResult<IReadOnlyList<RabbitMqPeekedMessage>>([]);
        }

        public Task<RabbitMqPublishResult> PublishToQueueAsync(DatabaseConnection connection, string vhost, string queue, string jsonPayload, CancellationToken ct)
        {
            PublishCalls++;
            if (PublishError is not null) throw PublishError;
            return Task.FromResult(new RabbitMqPublishResult(vhost, "queue", queue, true));
        }

        public Task<RabbitMqPublishResult> PublishToExchangeAsync(
            DatabaseConnection connection, string vhost, string exchange, string routingKey, string jsonPayload, CancellationToken ct)
        {
            PublishCalls++;
            if (PublishError is not null) throw PublishError;
            return Task.FromResult(new RabbitMqPublishResult(vhost, "exchange", exchange, true));
        }
    }

    private sealed class RecordingAudit : IAuditLogger
    {
        public List<AuditEvent> Entries { get; } = [];

        public ValueTask RecordAsync(AuditEvent entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeStore(DatabaseConnection? found) : IDatabaseConnectionStore
    {
        public DatabaseConnection? Current { get; set; } = found;

        public Task<DatabaseConnection?> FindAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(Current is not null && Current.Id == id ? Current : null);

        public Task<IReadOnlyList<DatabaseConnection>> ListAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task UpsertAsync(DatabaseConnection connection, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> RemoveAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();

        public Task MarkConnectedAsync(string id, DateTimeOffset at, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
