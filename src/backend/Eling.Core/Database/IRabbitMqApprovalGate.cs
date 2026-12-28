namespace Eling.Core.Database;

/// <summary>
/// Asks a person, or a standing auto-allow window, to approve one RabbitMQ write
/// (<c>rmq.publish</c> or <c>rmq.consume</c>) and waits for the answer.
/// </summary>
public interface IRabbitMqApprovalGate
{
    Task<RabbitMqApprovalOutcome> RequestAsync(RabbitMqApprovalRequest request, CancellationToken ct = default);
}
