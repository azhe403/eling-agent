using Eling.Core.Database;
using Eling.Core.Database.Mongo;

namespace Eling.Backend.Tests;

/// <summary>Records the last write and answers it, or fails with <see cref="Failure"/> when one is set.</summary>
internal sealed class StubMongoWriteService : IMongoWriteService
{
    public MongoOperationException? Failure { get; set; }

    public int Matched { get; set; } = 1;

    public object? Last { get; private set; }

    public Task<MongoInsertResult> InsertAsync(DatabaseConnection connection, MongoInsertRequest request, CancellationToken ct) =>
        Answer(request, new MongoInsertResult(1, []));

    public int CountDocuments(string? documents) => 1;

    public Task<MongoWriteResult> UpdateAsync(DatabaseConnection connection, MongoUpdateRequest request, CancellationToken ct) =>
        Answer(request, new MongoWriteResult(Matched, request.DryRun ? 0 : Matched));

    public Task<MongoWriteResult> DeleteAsync(DatabaseConnection connection, MongoDeleteRequest request, CancellationToken ct) =>
        Answer(request, new MongoWriteResult(Matched, request.DryRun ? 0 : Matched));

    public Task<MongoWriteResult> ReplaceAsync(DatabaseConnection connection, MongoReplaceRequest request, CancellationToken ct) =>
        Answer(request, new MongoWriteResult(1, 1));

    private Task<T> Answer<T>(object request, T value)
    {
        Last = request;
        return Failure is null ? Task.FromResult(value) : Task.FromException<T>(Failure);
    }
}
