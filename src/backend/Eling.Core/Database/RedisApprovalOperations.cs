namespace Eling.Core.Database;

/// <summary>
/// The operation names a Redis approval request carries and a grant names.
/// Spelled once so the request, the grant and the dashboard cannot drift: a
/// grant covers an operation only when the two strings are equal.
/// </summary>
public static class RedisApprovalOperations
{
    public const string Set = "redis.set";

    public const string Expire = "redis.expire";

    public const string Delete = "redis.delete";
}
