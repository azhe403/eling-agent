using Eling.Core.Database;

namespace Eling.Backend.Mcp;

/// <summary>
/// One mongo_* write as the approver sees it. <c>Statement</c> is the call in
/// shell form; <c>Permitted</c> reads the connection's own switch for this verb.
/// </summary>
internal sealed record MongoToolWrite(
    string ConnectionId,
    string? Database,
    string Collection,
    string Action,
    string Operation,
    string Reason,
    string Statement,
    Func<DatabaseConnection, bool> Permitted,
    int? MaxAffected = null);

/// <summary>
/// What a write came to before anyone is asked: how many documents it touches,
/// and the answer itself when there is nothing to approve.
/// </summary>
internal sealed record MongoWritePreflight<T>(
    int Count,
    T? Settled)
    where T : class;
