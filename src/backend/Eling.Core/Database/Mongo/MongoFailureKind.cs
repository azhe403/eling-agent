namespace Eling.Core.Database.Mongo;

/// <summary>Why a MongoDB read or write failed, as far as the caller needs to know.</summary>
public enum MongoFailureKind
{
    /// <summary>The request itself is wrong: bad JSON, a refused stage, a server-side rejection.</summary>
    BadRequest,

    /// <summary>The server refused the account: wrong credentials or a missing privilege.</summary>
    Unauthenticated,

    /// <summary>The server could not be reached or answered too late.</summary>
    Unavailable,

    /// <summary>The connection does not permit the write.</summary>
    Forbidden,

    /// <summary>The document changed, or went away, after the caller read it.</summary>
    Conflict
}
