using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver;

namespace Eling.Core.Database.Mongo;

/// <inheritdoc cref="IMongoReadService"/>
public sealed class MongoReadService : IMongoReadService
{
    private const int UnauthorizedCode = 13;
    private const int AuthenticationFailedCode = 18;
    private const int MaxFieldDepth = 3;
    private const long MaxSafeInteger = 9_007_199_254_740_991;

    internal static readonly JsonWriterSettings RelaxedJson = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

    private readonly IMongoClientCache _mongoClients;
    private readonly ILogger<MongoReadService> _logger;

    public MongoReadService(IMongoClientCache clients, ILogger<MongoReadService> logger)
    {
        _mongoClients = clients;
        _logger = logger;
    }

    public Task<MongoPingResult> PingAsync(DatabaseConnection connection, CancellationToken ct) =>
        RunAsync(connection, "ping", async client =>
        {
            var admin = client.GetDatabase("admin");
            var sw = Stopwatch.StartNew();
            // buildInfo answers without credentials; listing the databases does
            // not, so missing credentials cannot pass the test.
            var info = await admin.RunCommandAsync<BsonDocument>(new BsonDocument("buildInfo", 1), cancellationToken: ct);
            await admin.RunCommandAsync<BsonDocument>(
                new BsonDocument { { "listDatabases", 1 }, { "nameOnly", true } }, cancellationToken: ct);
            sw.Stop();
            return new MongoPingResult(info.GetValue("version", "unknown").ToString() ?? "unknown", sw.ElapsedMilliseconds);
        });

    public Task<IReadOnlyList<string>> ListServerDatabasesAsync(DatabaseConnection connection, CancellationToken ct) =>
        RunAsync(connection, "list databases", async client =>
        {
            using var cursor = await client.ListDatabaseNamesAsync(ct);
            var names = await cursor.ToListAsync(ct);
            return (IReadOnlyList<string>)[.. names.Order(StringComparer.OrdinalIgnoreCase)];
        });

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(DatabaseConnection connection, CancellationToken ct)
    {
        var named = NamedDatabase(connection);
        return named is not null ? [named] : await ListServerDatabasesAsync(connection, ct);
    }

    public Task<IReadOnlyList<MongoCollectionInfo>> ListCollectionsAsync(
        DatabaseConnection connection,
        string? database,
        CancellationToken ct) =>
        RunAsync(connection, "list collections", async client =>
        {
            // Names only, and only the ones the account may read: the full listing
            // needs a privilege a read-only account of one collection lacks.
            var command = new BsonDocument
            {
                { "listCollections", 1 },
                { "nameOnly", true },
                { "authorizedCollections", true },
                { "cursor", new BsonDocument("batchSize", 10_000) },
            };
            var answer = await client.GetDatabase(ResolveDatabase(connection, database))
                .RunCommandAsync<BsonDocument>(command, cancellationToken: ct);
            return (IReadOnlyList<MongoCollectionInfo>)
            [
                .. answer["cursor"]["firstBatch"].AsBsonArray
                    .Select(item => new MongoCollectionInfo(
                        item["name"].AsString,
                        item.AsBsonDocument.GetValue("type", "collection").AsString))
                    .Where(item => !item.Name.StartsWith("system.", StringComparison.Ordinal))
                    .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            ];
        });

    public Task<MongoCollectionDetail> GetCollectionAsync(
        DatabaseConnection connection,
        string? database,
        string collection,
        CancellationToken ct) =>
        RunAsync(connection, "inspect collection", async client =>
        {
            var databaseName = ResolveDatabase(connection, database);
            var target = Collection(client, databaseName, collection);
            var stats = await ReadStatsAsync(target, ct);
            var indexes = await ReadIndexesAsync(target, ct);
            var sample = await (await target.AggregateAsync<BsonDocument>(
                new[] { new BsonDocument("$sample", new BsonDocument("size", MongoReadLimits.SampleSize)) },
                AggregateOptions(),
                ct)).ToListAsync(ct);

            return new MongoCollectionDetail(
                databaseName,
                collection,
                ReadLong(stats, "count"),
                ReadLong(stats, "size"),
                ReadLong(stats, "storageSize"),
                [.. indexes.Select(ToJson)],
                sample.Count,
                DescribeFields(sample));
        });

    public Task<MongoDocumentPage> FindAsync(
        DatabaseConnection connection,
        MongoFindRequest request,
        CancellationToken ct) =>
        RunAsync(connection, "find", async client =>
        {
            var filter = MongoQueryGuard.ParseDocument(request.Filter, "filter");
            var projection = MongoQueryGuard.ParseDocument(request.Projection, "projection");
            var sort = MongoQueryGuard.ParseDocument(request.Sort, "sort");
            var limit = Math.Clamp(request.Limit, 1, MongoReadLimits.MaxLimit);

            var options = new FindOptions<BsonDocument, BsonDocument>
            {
                Skip = Math.Max(0, request.Skip),
                // One more than asked: whether it arrives is the "has more" answer.
                Limit = limit + 1,
                MaxTime = MongoReadLimits.Operation,
            };
            if (projection.ElementCount > 0) options.Projection = projection;
            if (sort.ElementCount > 0) options.Sort = sort;

            var target = Collection(client, ResolveDatabase(connection, request.Database), request.Collection);
            using var cursor = await target.FindAsync<BsonDocument>(filter, options, ct);
            return await ReadPageAsync(cursor, limit, ct);
        });

    public Task<long> CountAsync(
        DatabaseConnection connection,
        string? database,
        string collection,
        string? filter,
        CancellationToken ct) =>
        RunAsync(connection, "count", async client =>
        {
            var parsed = MongoQueryGuard.ParseDocument(filter, "filter");
            return await Collection(client, ResolveDatabase(connection, database), collection)
                .CountDocumentsAsync(parsed, new CountOptions { MaxTime = MongoReadLimits.Operation }, ct);
        });

    public Task<MongoDocumentPage> AggregateAsync(
        DatabaseConnection connection,
        string? database,
        string collection,
        string? pipeline,
        int limit,
        CancellationToken ct) =>
        RunAsync(connection, "aggregate", async client =>
        {
            var bounded = Math.Clamp(limit, 1, MongoReadLimits.MaxLimit);
            var stages = MongoQueryGuard.ParsePipeline(pipeline)
                .Append(new BsonDocument("$limit", bounded + 1))
                .ToArray();
            var target = Collection(client, ResolveDatabase(connection, database), collection);
            using var cursor = await target.AggregateAsync<BsonDocument>(stages, AggregateOptions(), ct);
            return await ReadPageAsync(cursor, bounded, ct);
        });

    private static AggregateOptions AggregateOptions() => new() { MaxTime = MongoReadLimits.Operation };

    private static string? NamedDatabase(DatabaseConnection connection) =>
        DatabaseConnectionStringFactory.Parse(DatabaseProvider.MongoDb, connection.ConnectionString)?.Database;

    internal static string ResolveDatabase(DatabaseConnection connection, string? database)
    {
        if (!string.IsNullOrWhiteSpace(database)) return database.Trim();
        return NamedDatabase(connection)
            ?? throw new MongoOperationException(MongoFailureKind.BadRequest,
                "database is required: this connection names none; list them first");
    }

    internal static IMongoCollection<BsonDocument> Collection(IMongoClient client, string database, string collection)
    {
        if (string.IsNullOrWhiteSpace(collection))
        {
            throw new MongoOperationException(MongoFailureKind.BadRequest, "collection is required");
        }

        return client.GetDatabase(database).GetCollection<BsonDocument>(collection);
    }

    private async Task<BsonDocument?> ReadStatsAsync(IMongoCollection<BsonDocument> target, CancellationToken ct)
    {
        try
        {
            var stage = new BsonDocument("$collStats", new BsonDocument("storageStats", new BsonDocument()));
            using var cursor = await target.AggregateAsync<BsonDocument>(new[] { stage }, AggregateOptions(), ct);
            // A sharded collection answers with one document per shard.
            var shards = (await cursor.ToListAsync(ct)).ConvertAll(shard => shard["storageStats"].AsBsonDocument);
            if (shards.Count == 0) return null;
            var total = new BsonDocument();
            foreach (var name in new[] { "count", "size", "storageSize" })
            {
                total[name] = shards.Sum(shard => ReadLong(shard, name) ?? 0);
            }

            return total;
        }
        catch (MongoCommandException ex)
        {
            // A view has no storage, and an account may lack collStats. Neither
            // is a reason to hide the indexes and the fields.
            _logger.LogDebug(ex, "MongoDB storage stats are not available");
            return null;
        }
    }

    private async Task<IReadOnlyList<BsonDocument>> ReadIndexesAsync(IMongoCollection<BsonDocument> target, CancellationToken ct)
    {
        try
        {
            using var cursor = await target.Indexes.ListAsync(ct);
            return await cursor.ToListAsync(ct);
        }
        catch (MongoCommandException ex)
        {
            _logger.LogDebug(ex, "MongoDB indexes are not available");
            return [];
        }
    }

    private static long? ReadLong(BsonDocument? document, string name) =>
        document is not null && document.TryGetValue(name, out var value) && value.IsNumeric ? value.ToInt64() : null;

    private static async Task<MongoDocumentPage> ReadPageAsync(IAsyncCursor<BsonDocument> cursor, int limit, CancellationToken ct)
    {
        var documents = new List<JsonElement>();
        var characters = 0;
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var document in cursor.Current)
            {
                if (documents.Count == limit) return new MongoDocumentPage(documents, HasMore: true, Truncated: false);

                var json = ((BsonDocument)KeepLargeIntegers(document)).ToJson(RelaxedJson);
                characters += json.Length;
                // The first document always goes out, or a large one could never be read.
                if (documents.Count > 0 && characters > MongoReadLimits.MaxPageCharacters)
                {
                    return new MongoDocumentPage(documents, HasMore: true, Truncated: true);
                }

                documents.Add(ParseJson(json));
            }
        }

        return new MongoDocumentPage(documents, HasMore: false, Truncated: false);
    }

    /// <summary>
    /// Writes a number past 2^53 as <c>{"$numberLong": "..."}</c> or <c>$numberDouble</c>. Relaxed JSON
    /// prints it as a bare number, which every JavaScript reader rounds or rewrites silently.
    /// </summary>
    internal static BsonValue KeepLargeIntegers(BsonValue value) => value switch
    {
        BsonDocument document => new BsonDocument(
            document.Select(element => new BsonElement(element.Name, KeepLargeIntegers(element.Value)))),
        BsonArray array => new BsonArray(array.Select(KeepLargeIntegers)),
        BsonInt64 { Value: > MaxSafeInteger or < -MaxSafeInteger } large =>
            new BsonDocument("$numberLong", large.Value.ToString(CultureInfo.InvariantCulture)),
        // A browser writes a whole Double this large as bare digits, which read back as an integer or not at all.
        BsonDouble { Value: > MaxSafeInteger or < -MaxSafeInteger } large when double.IsFinite(large.Value) =>
            new BsonDocument("$numberDouble", large.Value.ToString("R", CultureInfo.InvariantCulture)),
        _ => value,
    };

    private static JsonElement ToJson(BsonDocument document) => ParseJson(document.ToJson(RelaxedJson));

    internal static JsonElement ParseJson(string json)
    {
        // BSON nests up to 100 levels, past the parser's default of 64.
        using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 });
        return parsed.RootElement.Clone();
    }

    private static IReadOnlyList<MongoFieldInfo> DescribeFields(IReadOnlyList<BsonDocument> sample)
    {
        var types = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var document in sample) Visit(document, string.Empty, 1);

        return [.. types.Select(pair => new MongoFieldInfo(pair.Key, [.. pair.Value], seen[pair.Key]))];

        void Visit(BsonDocument document, string prefix, int depth)
        {
            foreach (var element in document)
            {
                var path = prefix + element.Name;
                if (!types.TryGetValue(path, out var held))
                {
                    // Documents keyed by data (an id per field) would list forever.
                    if (types.Count >= MongoReadLimits.MaxFields) continue;
                    types[path] = held = new SortedSet<string>(StringComparer.Ordinal);
                }

                held.Add(element.Value.BsonType.ToString());
                seen[path] = seen.GetValueOrDefault(path) + 1;
                if (element.Value is BsonDocument nested && depth < MaxFieldDepth) Visit(nested, path + ".", depth + 1);
            }
        }
    }

    /// <summary>One door to the driver: every failure leaves as a <see cref="MongoOperationException"/>.</summary>
    private async Task<T> RunAsync<T>(DatabaseConnection connection, string operation, Func<IMongoClient, Task<T>> read)
    {
        try
        {
            return await read(_mongoClients.GetOrCreate(connection));
        }
        catch (Exception ex) when (ex is not MongoOperationException and not OperationCanceledException)
        {
            _logger.LogWarning(ex, "MongoDB {Operation} failed for {Id}", operation, connection.Id);
            throw Translate(ex);
        }
    }

    internal static MongoOperationException Translate(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is MongoAuthenticationException
                or MongoCommandException { Code: UnauthorizedCode or AuthenticationFailedCode })
            {
                return new MongoOperationException(MongoFailureKind.Unauthenticated,
                    "authentication failed: check the credentials, the authSource and the account's privileges", ex);
            }
        }

        return ex switch
        {
            MongoExecutionTimeoutException => new MongoOperationException(MongoFailureKind.BadRequest,
                $"the query ran longer than {MongoReadLimits.Operation.TotalSeconds:0} seconds; narrow it or use an index", ex),
            MongoWriteException { WriteError: { } error } => new MongoOperationException(MongoFailureKind.BadRequest,
                $"mongodb rejected the write ({error.Category}): {error.Message}", ex),
            MongoCommandException command => new MongoOperationException(MongoFailureKind.BadRequest,
                $"mongodb rejected the request ({command.CodeName ?? command.Code.ToString()}): {command.ErrorMessage}", ex),
            ArgumentException => new MongoOperationException(MongoFailureKind.BadRequest,
                "the database or collection name is not valid", ex),
            _ => new MongoOperationException(MongoFailureKind.Unavailable, "mongodb unavailable", ex),
        };
    }
}
