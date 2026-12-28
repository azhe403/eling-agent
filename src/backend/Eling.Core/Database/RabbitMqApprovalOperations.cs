namespace Eling.Core.Database;

/// <summary>
/// The operation names a RabbitMQ approval request carries and a grant names. A
/// grant covers an operation only when the two strings are equal.
/// </summary>
public static class RabbitMqApprovalOperations
{
    public const string Publish = "rmq.publish";

    public const string Consume = "rmq.consume";
}
