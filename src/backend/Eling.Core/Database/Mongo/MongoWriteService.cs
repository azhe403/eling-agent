using System.Text.Json;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Eling.Core.Database.Mongo;

/// <inheritdoc cref="IMongoWriteService"/>
public sealed class MongoWriteService : IMongoWriteService
{
    private const string IdField = "_id";

    private readonly IMongoClientCache _mongoClients;
    private readonly ILogger<MongoWriteService> _logger;

    public MongoWriteService(IMongoClientCache clients, ILogger<MongoWriteService> logger)
    {
        _mongoClients = clients;
        _logger = logger;
    }

    public Task<MongoInsertResult> InsertAsync(DatabaseConnection connection, MongoInsertRequest request, CancellationToken ct) =>
        RunAsync(connection, "insert", request.Database, request.Collection, async target =>
        {
            var documents = ParseDocuments(request.Documents);
            try
            {
                await SendAsync(() => target.InsertManyAsync(documents, cancellationToken: CancellationToken.None));
            }
            catch (MongoBulkWriteException<BsonDocument> ex) when (ex.WriteErrors.Count > 0)
            {
                // The insert is ordered: it stops at the first refusal, and the
                // documents before that one stay in the collection.
                var error = ex.WriteErrors[0];
                throw new MongoOperationException(MongoFailureKind.BadRequest,
                    $"mongodb rejected document {error.Index + 1} of {documents.Count} ({error.Category}): {error.Message}; "
                    + $"{ex.Result.InsertedCount} before it were inserted", ex);
            }

            return new MongoInsertResult(documents.Count, [.. documents.Select(document => ToJson(document[IdField]))]);
        });

    public int CountDocuments(string? documents) => ParseDocuments(documents).Count;

    public Task<MongoWriteResult> UpdateAsync(DatabaseConnection connection, MongoUpdateRequest request, CancellationToken ct) =>
        RunAsync(connection, "update", request.Database, request.Collection, async target =>
        {
            var filter = ParseFilter(request.Filter);
            var update = MongoQueryGuard.ParseDocument(request.Update, "update");
            if (update.ElementCount == 0 || update.Names.Any(name => !name.StartsWith('$')))
            {
                throw new MongoOperationException(MongoFailureKind.BadRequest,
                    "update must hold only update operators, such as {\"$set\": {...}}");
            }

            var ids = await MatchAsync(target, filter, request.MaxAffected, ct);
            if (request.DryRun || ids.Count == 0) return new MongoWriteResult(ids.Count, 0);

            var result = await SendAsync(() =>
                target.UpdateManyAsync(OnlyThese(ids, filter), update, cancellationToken: CancellationToken.None));
            return new MongoWriteResult(result.MatchedCount, result.ModifiedCount);
        });

    public Task<MongoWriteResult> DeleteAsync(DatabaseConnection connection, MongoDeleteRequest request, CancellationToken ct) =>
        RunAsync(connection, "delete", request.Database, request.Collection, async target =>
        {
            var filter = ParseFilter(request.Filter);
            var ids = await MatchAsync(target, filter, request.MaxAffected, ct);
            if (request.DryRun || ids.Count == 0) return new MongoWriteResult(ids.Count, 0);

            var result = await SendAsync(() => target.DeleteManyAsync(OnlyThese(ids, filter), CancellationToken.None));
            return new MongoWriteResult(ids.Count, result.DeletedCount);
        });

    public Task<MongoWriteResult> ReplaceAsync(DatabaseConnection connection, MongoReplaceRequest request, CancellationToken ct) =>
        RunAsync(connection, "replace", request.Database, request.Collection, async target =>
        {
            var original = MongoQueryGuard.ParseData(request.Original, "original");
            var edited = MongoQueryGuard.ParseData(request.Edited, "document");
            if (!original.TryGetValue(IdField, out var id))
            {
                throw new MongoOperationException(MongoFailureKind.BadRequest, "the original document has no _id");
            }

            if (!edited.TryGetValue(IdField, out var editedId) || !MongoDocumentMerge.Same(id, editedId))
            {
                throw new MongoOperationException(MongoFailureKind.BadRequest,
                    "_id cannot be changed or removed; insert a new document instead");
            }

            var options = new FindOptions<BsonDocument, BsonDocument> { Limit = 1, MaxTime = MongoReadLimits.Operation };
            using var cursor = await target.FindAsync<BsonDocument>(ById(id), options, ct);
            var stored = await cursor.FirstOrDefaultAsync(ct)
                ?? throw new MongoOperationException(MongoFailureKind.Conflict, "the document no longer exists");
            var shown = BsonDocument.Parse(ToText(stored));
            if (!MongoDocumentMerge.Same(shown, original)) throw Changed();

            var merged = MongoDocumentMerge.Merge(stored, shown, edited);
            if (merged.Equals(stored)) return new MongoWriteResult(1, 0);

            // The whole stored document is part of the filter, so a write that
            // lands between the read above and this one is not overwritten.
            var unchanged = new BsonDocument("$expr",
                new BsonDocument("$eq", new BsonArray { "$$ROOT", new BsonDocument("$literal", stored) }));
            var result = await SendAsync(() => target.ReplaceOneAsync(
                new BsonDocument("$and", new BsonArray { ById(stored[IdField]), unchanged }),
                merged,
                cancellationToken: CancellationToken.None));
            return result.MatchedCount == 0 ? throw Changed() : new MongoWriteResult(1, result.ModifiedCount);
        });

    private static MongoOperationException Changed() => new(MongoFailureKind.Conflict,
        "the document was changed after it was opened; load it again and redo the edit");

    private static BsonDocument ById(BsonValue id) => new(IdField, new BsonDocument("$eq", id));

    private static BsonDocument OnlyThese(IReadOnlyList<BsonValue> ids, BsonDocument filter) =>
        new("$and", new BsonArray { new BsonDocument(IdField, new BsonDocument("$in", new BsonArray(ids))), filter });

    private static BsonDocument ParseFilter(string? text)
    {
        var filter = MongoQueryGuard.ParseDocument(text, "filter");
        return filter.ElementCount > 0
            ? filter
            : throw new MongoOperationException(MongoFailureKind.BadRequest,
                "filter must not be empty: an empty one matches every document");
    }

    private static List<BsonDocument> ParseDocuments(string? text)
    {
        List<BsonDocument> documents;
        if (text?.TrimStart().StartsWith('[') == true)
        {
            BsonArray array;
            try
            {
                array = BsonSerializer.Deserialize<BsonArray>(text);
            }
            catch (Exception ex)
            {
                throw new MongoOperationException(MongoFailureKind.BadRequest,
                    $"documents must be a JSON object or an array of them: {ex.Message}", ex);
            }

            if (array.Any(item => !item.IsBsonDocument))
            {
                throw new MongoOperationException(MongoFailureKind.BadRequest, "every document must be a JSON object");
            }

            documents = [.. array.Select(item => item.AsBsonDocument)];
        }
        else
        {
            documents = [MongoQueryGuard.ParseData(text, "document")];
        }

        return documents.Count is >= 1 and <= MongoWriteLimits.MaxInsert
            ? documents
            : throw new MongoOperationException(MongoFailureKind.BadRequest,
                $"an insert takes 1 to {MongoWriteLimits.MaxInsert} documents, not {documents.Count}");
    }

    /// <summary>The ids of the documents a write will touch, or a refusal when there are more than allowed.</summary>
    private static async Task<IReadOnlyList<BsonValue>> MatchAsync(
        IMongoCollection<BsonDocument> target,
        BsonDocument filter,
        int maxAffected,
        CancellationToken ct)
    {
        if (maxAffected is < 1 or > MongoWriteLimits.MaxAffected)
        {
            throw new MongoOperationException(MongoFailureKind.BadRequest,
                $"maxAffected must be between 1 and {MongoWriteLimits.MaxAffected}");
        }

        var options = new FindOptions<BsonDocument, BsonDocument>
        {
            Projection = new BsonDocument(IdField, 1),
            Limit = maxAffected + 1,
            MaxTime = MongoReadLimits.Operation,
        };
        using var cursor = await target.FindAsync<BsonDocument>(filter, options, ct);
        var found = await cursor.ToListAsync(ct);
        return found.Count <= maxAffected
            ? found.ConvertAll(document => document[IdField])
            : throw new MongoOperationException(MongoFailureKind.BadRequest,
                $"the filter matches more than {maxAffected} documents; nothing was written. Narrow the filter or raise maxAffected");
    }

    private static Task SendAsync(Func<Task> write) => SendAsync(async () =>
    {
        await write();
        return true;
    });

    /// <summary>Runs the write itself: a lost answer is reported as unknown, never as a failure to write.</summary>
    private static async Task<T> SendAsync<T>(Func<Task<T>> write)
    {
        try
        {
            return await write();
        }
        catch (MongoAuthenticationException)
        {
            // Refused before anything was sent; Translate names the cause.
            throw;
        }
        catch (MongoConnectionException ex)
        {
            throw new MongoOperationException(MongoFailureKind.Unavailable,
                "the connection was lost during the write, which may have been applied; read the data back before trying again", ex);
        }
        catch (Exception ex) when (ex is MongoWriteConcernException or MongoWriteException { WriteError: null })
        {
            throw new MongoOperationException(MongoFailureKind.Unavailable,
                "the write was applied but the replica set did not confirm it; read the data back", ex);
        }
    }

    private async Task<T> RunAsync<T>(
        DatabaseConnection connection,
        string operation,
        string? database,
        string collection,
        Func<IMongoCollection<BsonDocument>, Task<T>> write)
    {
        if (connection.ReadOnly)
        {
            throw new MongoOperationException(MongoFailureKind.Forbidden, MongoRequirement.ReadOnly(connection));
        }

        try
        {
            var databaseName = MongoReadService.ResolveDatabase(connection, database);
            return await write(MongoReadService.Collection(_mongoClients.GetOrCreate(connection), databaseName, collection));
        }
        catch (MongoOperationException ex)
        {
            _logger.LogWarning(ex, "MongoDB {Operation} was not completed for {Id}", operation, connection.Id);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "MongoDB {Operation} failed for {Id}", operation, connection.Id);
            throw MongoReadService.Translate(ex);
        }
    }

    private static string ToText(BsonDocument document) =>
        MongoReadService.KeepLargeIntegers(document).ToJson(MongoReadService.RelaxedJson);

    private static JsonElement ToJson(BsonValue value) =>
        MongoReadService.ParseJson(ToText(new BsonDocument("v", value))).GetProperty("v");
}
