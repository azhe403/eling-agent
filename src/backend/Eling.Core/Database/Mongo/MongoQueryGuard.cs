using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace Eling.Core.Database.Mongo;

/// <summary>
/// Reads the JSON a caller sent into BSON and refuses what a read must not run:
/// the two stages that write (<c>$out</c>, <c>$merge</c>), the ones that never
/// finish, and every operator that runs JavaScript on the server.
/// </summary>
public static class MongoQueryGuard
{
    private static readonly HashSet<string> RefusedOperators = new(StringComparer.Ordinal)
    {
        "$out",
        "$merge",
        "$changeStream",
        "$where",
        "$function",
        "$accumulator",
    };

    /// <summary>One clause of a find; blank text is an empty document.</summary>
    public static BsonDocument ParseDocument(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var document = ParseData(text, name);
        Check(document, name);
        return document;
    }

    /// <summary>A document to store. It is data, not a query, so no operator in it is refused.</summary>
    public static BsonDocument ParseData(string? text, string name)
    {
        try
        {
            return BsonDocument.Parse(text ?? string.Empty);
        }
        catch (Exception ex)
        {
            throw new MongoOperationException(MongoFailureKind.BadRequest, $"{name} must be a JSON object: {ex.Message}", ex);
        }
    }

    /// <summary>An aggregation pipeline: a JSON array of stages.</summary>
    public static IReadOnlyList<BsonDocument> ParsePipeline(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        BsonArray array;
        try
        {
            array = BsonSerializer.Deserialize<BsonArray>(text);
        }
        catch (Exception ex)
        {
            throw new MongoOperationException(MongoFailureKind.BadRequest, $"pipeline must be a JSON array of stages: {ex.Message}", ex);
        }

        if (array.Any(stage => !stage.IsBsonDocument))
        {
            throw new MongoOperationException(MongoFailureKind.BadRequest, "every pipeline stage must be a JSON object");
        }

        Check(array, "pipeline");
        return [.. array.Select(stage => stage.AsBsonDocument)];
    }

    // Walks the whole tree: a refused operator can sit inside $lookup, $facet,
    // $unionWith or $expr as well as at the top.
    private static void Check(BsonValue value, string name)
    {
        switch (value)
        {
            case BsonDocument document:
                foreach (var element in document)
                {
                    if (RefusedOperators.Contains(element.Name))
                    {
                        throw new MongoOperationException(MongoFailureKind.BadRequest,
                            $"{element.Name} is not allowed in {name}: stages that write or never finish and server-side JavaScript are refused");
                    }

                    Check(element.Value, name);
                }

                break;
            case BsonArray array:
                foreach (var item in array) Check(item, name);
                break;
        }
    }
}
