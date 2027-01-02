using MongoDB.Bson;

namespace Eling.Core.Database.Mongo;

/// <summary>
/// Carries an edit made on relaxed Extended JSON back onto the stored BSON.
/// That JSON does not tell an Int64 or a whole Double from an Int32, so saving
/// the text as it parses would change the type of numbers nobody touched. A
/// value the edit left alone keeps its stored form, and a changed number keeps
/// its stored type where the new value fits it.
/// </summary>
internal static class MongoDocumentMerge
{
    /// <summary>
    /// The document to store. <paramref name="shown"/> is the stored document
    /// after the trip through JSON, so it has the same shape as <paramref name="stored"/>.
    /// Stored fields keep their order, because a browser may reorder names that look like numbers.
    /// </summary>
    public static BsonDocument Merge(BsonDocument stored, BsonDocument shown, BsonDocument edited)
    {
        var merged = new BsonDocument();
        foreach (var element in stored)
        {
            if (edited.TryGetValue(element.Name, out var value))
            {
                merged.Add(element.Name, MergeValue(element.Value, shown[element.Name], value));
            }
        }

        foreach (var element in edited)
        {
            if (!stored.Contains(element.Name)) merged.Add(element);
        }

        return merged;
    }

    /// <summary>Equal as the reader sees them: field order and the width of a number do not count.</summary>
    public static bool Same(BsonValue left, BsonValue right)
    {
        if (left is BsonDocument a && right is BsonDocument b)
        {
            return a.ElementCount == b.ElementCount
                && a.All(element => b.TryGetValue(element.Name, out var other) && Same(element.Value, other));
        }

        if (left is BsonArray items && right is BsonArray others)
        {
            return items.Count == others.Count && !items.Where((item, i) => !Same(item, others[i])).Any();
        }

        if (IsPlainNumber(left) && IsPlainNumber(right))
        {
            return left.IsDouble || right.IsDouble
                ? left.ToDouble().Equals(right.ToDouble())
                : left.ToInt64() == right.ToInt64();
        }

        return left.Equals(right);
    }

    private static BsonValue MergeValue(BsonValue stored, BsonValue shown, BsonValue edited)
    {
        if (Same(shown, edited)) return stored;

        if (stored is BsonDocument document && edited is BsonDocument editedDocument)
        {
            return Merge(document, shown.AsBsonDocument, editedDocument);
        }

        if (stored is BsonArray array && edited is BsonArray editedArray)
        {
            return MergeArray(array, shown.AsBsonArray, editedArray);
        }

        if (stored is BsonDouble && IsPlainNumber(edited)) return new BsonDouble(edited.ToDouble());
        return stored is BsonInt64 && edited is BsonInt32 number ? new BsonInt64(number.Value) : edited;
    }

    // Items before and after the edited stretch are matched from both ends, so
    // adding or removing one item leaves the types of the others alone.
    private static BsonArray MergeArray(BsonArray stored, BsonArray shown, BsonArray edited)
    {
        var shorter = Math.Min(stored.Count, edited.Count);
        var head = 0;
        while (head < shorter && Same(shown[head], edited[head])) head++;
        var tail = 0;
        while (tail < shorter - head && Same(shown[shown.Count - 1 - tail], edited[edited.Count - 1 - tail])) tail++;

        var merged = new BsonArray(edited.Count);
        for (var i = 0; i < edited.Count; i++)
        {
            if (i < head)
            {
                merged.Add(stored[i]);
            }
            else if (i >= edited.Count - tail)
            {
                merged.Add(stored[stored.Count - (edited.Count - i)]);
            }
            else
            {
                merged.Add(stored.Count == edited.Count ? MergeValue(stored[i], shown[i], edited[i]) : edited[i]);
            }
        }

        return merged;
    }

    // Decimal128 is written as $numberDecimal, so it never loses its type.
    private static bool IsPlainNumber(BsonValue value) => value.IsInt32 || value.IsInt64 || value.IsDouble;
}
