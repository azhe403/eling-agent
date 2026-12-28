using System.IO;
using System.Net;
using System.Text;
using Eling.Backend.Database;
using Eling.Core.Database;
using Xunit;

namespace Eling.Backend.Tests.Database;

/// <summary>
/// The RabbitMQ management client against a fake HTTP handler: no broker is
/// reached. Pins the publish permission, the always-requeue body, the vhost encoding,
/// the routed answer and the credential-free error text.
/// </summary>
public sealed class RabbitMqManagementServiceTests
{
    private const string ConnectionString = "http://guest:s3cret@broker.internal:15672/";

    [Fact]
    public async Task Publish_Without_Permission_Is_Refused_Before_Any_Request()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"routed\":true}");
        var service = CreateService(handler);
        var connection = Connection(allowPublish: false);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishToQueueAsync(connection, "/", "orders", "{\"id\":1}", CancellationToken.None));

        Assert.Equal(RabbitMqRequirement.PublishNotPermitted, error.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Publish_To_Read_Only_Connection_Is_Refused()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"routed\":true}");
        var service = CreateService(handler);
        var connection = Connection(allowPublish: true) with { ReadOnly = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishToQueueAsync(connection, "/", "orders", "{\"id\":1}", CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Peek_Always_Sends_Ack_Requeue_True()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        await service.PeekAsync(Connection(), "/", "orders", 5, 1024, CancellationToken.None);

        Assert.Contains("\"ackmode\":\"ack_requeue_true\"", handler.Requests.Single().Body);
        Assert.DoesNotContain("\"ackmode\":\"ack\"", handler.Requests.Single().Body);
        Assert.Contains("\"truncate\":1024", handler.Requests.Single().Body);
    }

    [Fact]
    public async Task Peek_Rejects_Count_Above_The_Cap_Without_A_Request()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.PeekAsync(Connection(), "/", "orders", RabbitMqManagementService.MaxPeekCount + 1, 1024, CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Default_Vhost_Slash_Is_Encoded_As_Percent_2F()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        await service.ListQueuesAsync(Connection(), "/", CancellationToken.None);

        Assert.Equal("http://broker.internal:15672/api/queues/%2F", handler.Requests.Single().Uri);
    }

    [Fact]
    public async Task Queue_Inspection_Encodes_Vhost_And_Queue_As_Segments()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"name\":\"a/b\",\"vhost\":\"/\",\"arguments\":{}}", "[]");
        var service = CreateService(handler);

        await service.InspectQueueAsync(Connection(), "/", "a/b", CancellationToken.None);

        Assert.Equal("http://broker.internal:15672/api/queues/%2F/a%2Fb", handler.Requests[0].Uri);
        Assert.Equal("http://broker.internal:15672/api/queues/%2F/a%2Fb/bindings", handler.Requests[1].Uri);
    }

    [Fact]
    public async Task Publish_Not_Routed_Reports_Routed_False()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"routed\":false}");
        var service = CreateService(handler);

        var result = await service.PublishToQueueAsync(
            Connection(allowPublish: true), "/", "missing-queue", "{\"id\":1}", CancellationToken.None);

        Assert.False(result.Routed);
        Assert.Equal("queue", result.TargetKind);
        Assert.Equal("missing-queue", result.Target);
        var request = handler.Requests.Single();
        Assert.Equal("http://broker.internal:15672/api/exchanges/%2F/amq.default/publish", request.Uri);
        Assert.Contains("\"routing_key\":\"missing-queue\"", request.Body);
    }

    [Fact]
    public async Task Requests_Carry_Basic_Auth_From_The_Connection_String()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        await service.ListVhostsAsync(Connection(), CancellationToken.None);

        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes("guest:s3cret"));
        Assert.Equal($"Basic {expected}", handler.Requests.Single().Authorization);
    }

    [Fact]
    public async Task Rejected_Credentials_Error_Names_No_Secret()
    {
        var handler = new FakeHandler(HttpStatusCode.Unauthorized, "{\"error\":\"Unauthorized\",\"reason\":\"Login was refused\"}");
        var service = CreateService(handler);

        var error = await Assert.ThrowsAsync<RabbitMqApiException>(() =>
            service.ListVhostsAsync(Connection(), CancellationToken.None));

        Assert.Equal(401, error.Status);
        Assert.Equal("rabbitmq rejected the credentials (401)", error.Detail);
        Assert.DoesNotContain("s3cret", error.Detail);
        Assert.DoesNotContain("guest", error.Detail);
    }

    [Fact]
    public async Task Invalid_Json_Payload_Is_Refused_Without_A_Request()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"routed\":true}");
        var service = CreateService(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.PublishToQueueAsync(Connection(allowPublish: true), "/", "orders", "{not json", CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Vhost_Scoped_401_Names_The_Vhost_And_Points_To_rmq_list()
    {
        var handler = new FakeHandler(HttpStatusCode.Unauthorized, "{\"error\":\"Unauthorized\",\"reason\":\"Not Authorised\"}");
        var service = CreateService(handler);

        var error = await Assert.ThrowsAsync<RabbitMqApiException>(() =>
            service.InspectQueueAsync(Connection(), "/", "orders", CancellationToken.None));

        Assert.Equal(401, error.Status);
        Assert.Contains("vhost '/' is not accessible to this user (401)", error.Detail);
        Assert.Contains("it may not exist, or this user has no access to it", error.Detail);
        Assert.Contains("rmq_list with kind=vhosts", error.Detail);
        Assert.DoesNotContain("credentials", error.Detail);
        Assert.DoesNotContain("s3cret", error.Detail);
    }

    [Fact]
    public async Task Consume_Without_Permission_Is_Refused_Before_Any_Request()

    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ConsumeAsync(Connection(allowPublish: true), "/", "orders", 1, 1024, CancellationToken.None));

        Assert.Equal(RabbitMqRequirement.ConsumeNotPermitted, error.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Consume_Sends_Plain_Ack_Never_Requeue()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        await service.ConsumeAsync(Connection(allowConsume: true), "/", "orders", 1, 1024, CancellationToken.None);

        var body = handler.Requests.Single().Body;
        Assert.Contains("\"ackmode\":\"ack\"", body);
        Assert.DoesNotContain("requeue", body);
        Assert.Equal("http://broker.internal:15672/api/queues/%2F/orders/get", handler.Requests.Single().Uri);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(RabbitMqManagementService.MaxConsumeCount + 1)]
    public async Task Consume_Count_Outside_The_Cap_Is_Refused_Without_A_Request(int count)
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]");
        var service = CreateService(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ConsumeAsync(Connection(allowConsume: true), "/", "orders", count, 1024, CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Peek_Still_Requeues_While_Consume_Removes()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "[]", "[]");
        var service = CreateService(handler);
        var connection = Connection(allowConsume: true);

        await service.PeekAsync(connection, "/", "orders", 1, 1024, CancellationToken.None);
        await service.ConsumeAsync(connection, "/", "orders", 1, 1024, CancellationToken.None);

        Assert.Contains("\"ackmode\":\"ack_requeue_true\"", handler.Requests[0].Body);
        Assert.Contains("\"ackmode\":\"ack\"", handler.Requests[1].Body);
        Assert.DoesNotContain("\"ackmode\":\"ack\"", handler.Requests[0].Body);
    }

    [Theory]
    [InlineData(5672)]
    [InlineData(5671)]
    public async Task Unreachable_On_An_AMQP_Port_Names_Endpoint_Cause_And_The_Management_Port(int port)
    {
        var service = new RabbitMqManagementService(new FakeHttpClientFactory(new ThrowingHandler(
            new HttpRequestException("Connection reset", new IOException("Connection reset by peer")))));

        var error = await Assert.ThrowsAsync<RabbitMqApiException>(() =>
            service.ListVhostsAsync(ConnectionOn(port), CancellationToken.None));

        Assert.Null(error.Status);
        Assert.Equal(
            $"rabbitmq is unreachable at broker.internal:{port} (connection reset by peer); port {port} is the AMQP port: the HTTP management API is needed, usually port 15672",
            error.Detail);
        Assert.DoesNotContain("s3cret", error.Detail);
        Assert.DoesNotContain("guest", error.Detail);
    }

    [Fact]
    public async Task Refused_On_The_Management_Port_Names_The_Cause_Without_The_AMQP_Hint()
    {
        var service = new RabbitMqManagementService(new FakeHttpClientFactory(new ThrowingHandler(
            new HttpRequestException("No connection could be made because the target machine actively refused it."))));

        var error = await Assert.ThrowsAsync<RabbitMqApiException>(() =>
            service.ListVhostsAsync(ConnectionOn(15672), CancellationToken.None));

        Assert.Equal("rabbitmq is unreachable at broker.internal:15672 (connection refused)", error.Detail);
        Assert.DoesNotContain("s3cret", error.Detail);
        Assert.DoesNotContain("guest", error.Detail);
    }

    [Fact]
    public async Task Timeout_Names_The_Endpoint_And_Never_The_Credentials()
    {
        var service = new RabbitMqManagementService(new FakeHttpClientFactory(new ThrowingHandler(
            new TaskCanceledException("The operation was canceled."))));

        var error = await Assert.ThrowsAsync<RabbitMqApiException>(() =>
            service.ListVhostsAsync(ConnectionOn(15672), CancellationToken.None));

        Assert.Equal("rabbitmq did not answer in time at broker.internal:15672", error.Detail);
        Assert.DoesNotContain("s3cret", error.Detail);
    }

    private static DatabaseConnection ConnectionOn(int port) =>
        DatabaseConnection.Create(
            "broker",
            DatabaseProvider.RabbitMq,
            $"http://guest:s3cret@broker.internal:{port}/",
            DatabaseEnvironment.Development) with { Id = "rmq-port" };

    /// <summary>Fails every request with the given exception, as a dead socket or a timeout does.</summary>
    private sealed class ThrowingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(failure);
    }

    private static RabbitMqManagementService CreateService(FakeHandler handler) =>

        new(new FakeHttpClientFactory(handler));

    private static DatabaseConnection Connection(bool allowPublish = false, bool allowConsume = false) =>
        DatabaseConnection.Create(
            "broker",
            DatabaseProvider.RabbitMq,
            ConnectionString,
            DatabaseEnvironment.Development,
            allowRabbitMqPublish: allowPublish,
            allowRabbitMqConsume: allowConsume) with { Id = "rmq-test" };

    private sealed record Captured(
        string Uri,
        string? Authorization,
        string Body);

    private sealed record Answer(
        HttpStatusCode Status,
        string Body);

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Records every request and answers from a queue of canned bodies.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<Answer> _answers = new();
        private readonly List<Captured> _requests = [];

        /// <summary>One canned answer per call; the last one repeats once the queue runs out.</summary>
        public FakeHandler(HttpStatusCode status, params string[] bodies)
        {
            foreach (var body in bodies)
            {
                _answers.Enqueue(new Answer(status, body));
            }
        }

        public IReadOnlyList<Captured> Requests => _requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            _requests.Add(new Captured(
                request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization is { } auth ? $"{auth.Scheme} {auth.Parameter}" : null,
                body));

            var answer = _answers.Count > 1 ? _answers.Dequeue() : _answers.Peek();
            return new HttpResponseMessage(answer.Status)
            {
                Content = new StringContent(answer.Body, Encoding.UTF8, "application/json"),
            };

        }
    }
}
