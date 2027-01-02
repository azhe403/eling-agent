using Eling.Core.Database;
using Eling.Core.Database.Mongo;

namespace Eling.Backend.Tests;

/// <summary>Answers every read with an empty result, or with <see cref="Failure"/> when one is set.</summary>
internal sealed class StubMongoReadService : IMongoReadService
{
    private static readonly MongoDocumentPage EmptyPage = new([], false, false);

    public MongoOperationException? Failure { get; set; }

    public MongoFindRequest? LastFind { get; private set; }

    public Task<MongoPingResult> PingAsync(DatabaseConnection connection, CancellationToken ct) =>
        Answer(new MongoPingResult("8.0", 1));

    public Task<IReadOnlyList<string>> ListServerDatabasesAsync(DatabaseConnection connection, CancellationToken ct) =>
        Answer<IReadOnlyList<string>>(["shop"]);

    public Task<IReadOnlyList<string>> ListDatabasesAsync(DatabaseConnection connection, CancellationToken ct) =>
        Answer<IReadOnlyList<string>>(["shop"]);

    public Task<IReadOnlyList<MongoCollectionInfo>> ListCollectionsAsync(
        DatabaseConnection connection, string? database, CancellationToken ct) =>
        Answer<IReadOnlyList<MongoCollectionInfo>>([]);

    public Task<MongoCollectionDetail> GetCollectionAsync(
        DatabaseConnection connection, string? database, string collection, CancellationToken ct) =>
        Answer(new MongoCollectionDetail("shop", collection, 0, 0, 0, [], 0, []));

    public Task<MongoDocumentPage> FindAsync(DatabaseConnection connection, MongoFindRequest request, CancellationToken ct)
    {
        LastFind = request;
        return Answer(EmptyPage);
    }

    public Task<long> CountAsync(
        DatabaseConnection connection, string? database, string collection, string? filter, CancellationToken ct) =>
        Answer(0L);

    public Task<MongoDocumentPage> AggregateAsync(
        DatabaseConnection connection, string? database, string collection, string? pipeline, int limit, CancellationToken ct) =>
        Answer(EmptyPage);

    private Task<T> Answer<T>(T value) => Failure is null ? Task.FromResult(value) : Task.FromException<T>(Failure);
}
