using System.Net;
using System.Text;
using Eling.Backend.Database;
using Eling.Core.Database;
using Xunit;

namespace Eling.Backend.Tests.Database;

/// <summary>
/// Test-connection for a RabbitMQ connection: one authenticated management call.
/// Covers success, the vhost visibility note, a rejected password, an unreachable
/// broker and a user who sees no vhost. The password must never reach the answer.
/// </summary>
public sealed class RabbitMqConnectionTesterTests
{
    private const string ConnectionString = "http://guest:s3cret@broker.internal:15672/";

    [Fact]
    public async Task Test_Succeeds_When_Vhosts_Are_Listed()
    {
        var service = new VhostService(["/", "orders"]);

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal("connected to the RabbitMQ management API; 2 vhost(s) visible", result.Message);
    }

    [Fact]
    public async Task Test_Succeeds_With_A_Note_When_The_Default_Vhost_Is_Not_Visible()
    {
        var service = new VhostService(["orders"]);

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Contains("the default vhost '/' is not visible to this user", result.Message);
    }

    [Fact]
    public async Task Test_Fails_When_The_User_Sees_No_Vhost()
    {
        var service = new VhostService([]);

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("authenticated, but this user can see no vhost", result.Message);
    }

    [Fact]
    public async Task Test_Fails_With_The_Broker_Reason_For_A_Rejected_Password()
    {
        var service = new VhostService(new RabbitMqApiException(401, "rabbitmq rejected the credentials (401)"));

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("rabbitmq rejected the credentials (401)", result.Message);
    }

    [Fact]
    public async Task Test_Fails_With_A_Clear_Message_When_The_Broker_Is_Unreachable()
    {
        var service = new VhostService(new RabbitMqApiException(null, "rabbitmq is unreachable"));

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("rabbitmq is unreachable", result.Message);
    }

    [Fact]
    public async Task Real_Service_Rejected_Password_Answer_Never_Echoes_The_Password()
    {
        var service = new RabbitMqManagementService(new FakeFactory(new FixedHandler(HttpStatusCode.Unauthorized,
            "{\"error\":\"Unauthorized\",\"reason\":\"Login was refused\"}")));

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("rabbitmq rejected the credentials (401)", result.Message);
        Assert.DoesNotContain("s3cret", result.Message);
        Assert.DoesNotContain("guest", result.Message);
    }

    [Fact]
    public async Task Real_Service_Success_Path_Reports_Connected()
    {
        var service = new RabbitMqManagementService(new FakeFactory(new FixedHandler(HttpStatusCode.OK,
            "[{\"name\":\"/\"}]")));

        var result = await RabbitMqConnectionTester.TestAsync(service, Connection(), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Contains("connected to the RabbitMQ management API", result.Message);
    }

    private static DatabaseConnection Connection() =>
        DatabaseConnection.Create("broker", DatabaseProvider.RabbitMq, ConnectionString, DatabaseEnvironment.Development);

    /// <summary>Answers the vhost list from a fixed value or a fixed failure; the rest of the surface is out of scope.</summary>
    private sealed class VhostService : IRabbitMqManagementService
    {
        private readonly IReadOnlyList<string>? _names;
        private readonly RabbitMqApiException? _failure;

        public VhostService(IReadOnlyList<string> names) => _names = names;

        public VhostService(RabbitMqApiException failure) => _failure = failure;

        public Task<IReadOnlyList<RabbitMqVhostInfo>> ListVhostsAsync(DatabaseConnection connection, CancellationToken ct)
        {
            if (_failure is not null) throw _failure;
            IReadOnlyList<RabbitMqVhostInfo> list = _names!.Select(n => new RabbitMqVhostInfo(n)).ToList();
            return Task.FromResult(list);
        }

        public Task<IReadOnlyList<RabbitMqQueueInfo>> ListQueuesAsync(DatabaseConnection connection, string vhost, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RabbitMqExchangeInfo>> ListExchangesAsync(DatabaseConnection connection, string vhost, CancellationToken ct) => throw new NotSupportedException();
        public Task<RabbitMqQueueDetail> InspectQueueAsync(DatabaseConnection connection, string vhost, string queue, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RabbitMqPeekedMessage>> PeekAsync(DatabaseConnection connection, string vhost, string queue, int count, int maxPayloadBytes, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RabbitMqPeekedMessage>> ConsumeAsync(DatabaseConnection connection, string vhost, string queue, int count, int maxPayloadBytes, CancellationToken ct) => throw new NotSupportedException();
        public Task<RabbitMqPublishResult> PublishToQueueAsync(DatabaseConnection connection, string vhost, string queue, string jsonPayload, CancellationToken ct) => throw new NotSupportedException();
        public Task<RabbitMqPublishResult> PublishToExchangeAsync(DatabaseConnection connection, string vhost, string exchange, string routingKey, string jsonPayload, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FixedHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }
}
