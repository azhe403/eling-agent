namespace Eling.Core.Database.Mongo;

/// <summary>
/// A failed MongoDB read or write. The message is always safe to show to the caller: it
/// never carries the host or the account. The driver's own exception, which can
/// carry both, travels only as the inner exception, for the log.
/// </summary>
public sealed class MongoOperationException : Exception
{
    public MongoOperationException(MongoFailureKind kind, string callerSafeMessage, Exception? innerException = null)
        : base(callerSafeMessage, innerException)
    {
        Kind = kind;
    }

    public MongoFailureKind Kind { get; }
}
