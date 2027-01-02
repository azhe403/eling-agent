using System.Text.Json;

namespace Eling.Core.Database.Mongo;

/// <summary>The answer of a connection test.</summary>
public sealed record MongoPingResult(
    string Version,
    long LatencyMs);

/// <summary>One collection of a database: its name and its type (collection, view or timeseries).</summary>
public sealed record MongoCollectionInfo(
    string Name,
    string Type);

/// <summary>
/// One page of documents in relaxed Extended JSON. <c>HasMore</c> says the
/// result goes on past the page; <c>Truncated</c> says the page itself was cut
/// short because its documents passed the size cap.
/// </summary>
public sealed record MongoDocumentPage(
    IReadOnlyList<JsonElement> Documents,
    bool HasMore,
    bool Truncated);

/// <summary>One field seen in the sampled documents, with every BSON type it held.</summary>
public sealed record MongoFieldInfo(
    string Path,
    IReadOnlyList<string> Types,
    int SeenIn);

/// <summary>
/// One collection up close. The counts are the server's estimates and are null
/// when it does not report them, as for a view. The fields come from a random
/// sample, so a rare field can be missing.
/// </summary>
public sealed record MongoCollectionDetail(
    string Database,
    string Collection,
    long? DocumentCount,
    long? SizeBytes,
    long? StorageSizeBytes,
    IReadOnlyList<JsonElement> Indexes,
    int SampledDocuments,
    IReadOnlyList<MongoFieldInfo> Fields);

/// <summary>A find: each clause is a JSON object, or text in Extended JSON or mongo shell syntax.</summary>
public sealed record MongoFindRequest(
    string? Database,
    string Collection,
    string? Filter = null,
    string? Projection = null,
    string? Sort = null,
    int Skip = 0,
    int Limit = MongoReadLimits.DefaultLimit);
