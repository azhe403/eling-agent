namespace Eling.Core.Approval;

/// <summary>
/// Which tool family filed a request. Both kinds share one queue, one wait
/// limit and one grant model; the kind only tells the dashboard which fields
/// the request's payload carries.
/// </summary>
public static class ToolApprovalKind
{
    public const string Sql = "sql";

    public const string Redis = "redis";

    public const string RabbitMq = "rabbitmq";

    public const string Mongo = "mongodb";
}
