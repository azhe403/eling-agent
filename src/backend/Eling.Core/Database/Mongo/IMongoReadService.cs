namespace Eling.Core.Database.Mongo;

/// <summary>
/// The read-only contract for talking to a MongoDB server. Read-only is enforced
/// by construction: no member may create, update or delete anything, and the
/// aggregation refuses the stages that write. A blank database means the one the
/// connection string names. Every failure is a <see cref="MongoOperationException"/>.
/// </summary>
public interface IMongoReadService
{
    Task<MongoPingResult> PingAsync(DatabaseConnection connection, CancellationToken ct);

    /// <summary>The databases on the server, whatever the connection string names.</summary>
    Task<IReadOnlyList<string>> ListServerDatabasesAsync(DatabaseConnection connection, CancellationToken ct);

    /// <summary>The database the connection names, or every database on the server when it names none.</summary>
    Task<IReadOnlyList<string>> ListDatabasesAsync(DatabaseConnection connection, CancellationToken ct);

    Task<IReadOnlyList<MongoCollectionInfo>> ListCollectionsAsync(
        DatabaseConnection connection,
        string? database,
        CancellationToken ct);

    Task<MongoCollectionDetail> GetCollectionAsync(
        DatabaseConnection connection,
        string? database,
        string collection,
        CancellationToken ct);

    Task<MongoDocumentPage> FindAsync(DatabaseConnection connection, MongoFindRequest request, CancellationToken ct);

    Task<long> CountAsync(
        DatabaseConnection connection,
        string? database,
        string collection,
        string? filter,
        CancellationToken ct);

    Task<MongoDocumentPage> AggregateAsync(
        DatabaseConnection connection,
        string? database,
        string collection,
        string? pipeline,
        int limit,
        CancellationToken ct);
}
