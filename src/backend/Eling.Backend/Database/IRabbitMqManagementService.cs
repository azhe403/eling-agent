using Eling.Core.Database;

namespace Eling.Backend.Database;

/// <summary>
/// The RabbitMQ management HTTP API behind the <c>rmq_*</c> tools and the
/// dashboard browser. Reads never mutate the broker; the only write is a publish,
/// and it is refused unless the connection grants publish permission.
/// </summary>
public interface IRabbitMqManagementService
{
    Task<IReadOnlyList<RabbitMqVhostInfo>> ListVhostsAsync(DatabaseConnection connection, CancellationToken ct);

    Task<IReadOnlyList<RabbitMqQueueInfo>> ListQueuesAsync(DatabaseConnection connection, string vhost, CancellationToken ct);

    Task<IReadOnlyList<RabbitMqExchangeInfo>> ListExchangesAsync(DatabaseConnection connection, string vhost, CancellationToken ct);

    Task<RabbitMqQueueDetail> InspectQueueAsync(DatabaseConnection connection, string vhost, string queue, CancellationToken ct);

    /// <summary>
    /// Reads up to <paramref name="count"/> messages. Every one is requeued, so each comes
    /// back on the queue marked redelivered; no call removes a message.
    /// </summary>
    Task<IReadOnlyList<RabbitMqPeekedMessage>> PeekAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        int count,
        int maxPayloadBytes,
        CancellationToken ct);


    /// <summary>
    /// Removes up to <paramref name="count"/> messages from the queue (plain ack). They are gone:
    /// no consumer of that queue will receive them. Needs the connection consume permission.
    /// </summary>
    Task<IReadOnlyList<RabbitMqPeekedMessage>> ConsumeAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        int count,
        int maxPayloadBytes,
        CancellationToken ct);

    Task<RabbitMqPublishResult> PublishToQueueAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        string jsonPayload,
        CancellationToken ct);

    Task<RabbitMqPublishResult> PublishToExchangeAsync(
        DatabaseConnection connection,
        string vhost,
        string exchange,
        string routingKey,
        string jsonPayload,
        CancellationToken ct);
}
