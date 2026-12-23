using Eling.Core.Database;

namespace Eling.Core.Memory;

/// <summary>
/// The order a memory list is drawn in. The server applies it, before any
/// paging, so every client draws the same list.
///
/// <para>
/// <see cref="SortOrder.Ascending"/> is a column's natural order, the same rule
/// the connection list follows: a date reads newest first, a type reads A to Z.
/// <see cref="SortOrder.Descending"/> mirrors the column only; memories that tie
/// on it always read most recent first.
/// </para>
/// </summary>
public static class MemoryListSort
{
    /// <summary>The moment the memory was last changed.</summary>
    public const string UpdatedKey = "updated";

    /// <summary>The moment the memory was first saved.</summary>
    public const string CreatedKey = "created";

    /// <summary>The memory type, by name.</summary>
    public const string TypeKey = "type";

    /// <summary>
    /// The canonical key for a wire value, case-insensitive. An absent or
    /// unknown key is not an error: it answers <paramref name="fallback"/>, the
    /// order the endpoint had before it could be asked for one.
    /// </summary>
    public static string ResolveKey(string? value, string fallback) =>
        value?.Trim().ToLowerInvariant() switch
        {
            UpdatedKey => UpdatedKey,
            CreatedKey => CreatedKey,
            TypeKey => TypeKey,
            _ => fallback,
        };

    /// <summary>The same rows in the requested order; the source is not changed.</summary>
    /// <param name="rows">The rows to order.</param>
    /// <param name="memoryOf">The memory a row carries.</param>
    /// <param name="key">A canonical key; anything unknown orders by last update.</param>
    /// <param name="order">The direction the column runs in.</param>
    public static IReadOnlyList<T> Apply<T>(
        IEnumerable<T> rows,
        Func<T, Memory> memoryOf,
        string key,
        SortOrder order)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(memoryOf);

        var result = rows.ToList();
        result.Sort((left, right) => Compare(memoryOf(left), memoryOf(right), key, order));
        return result;
    }

    private static int Compare(Memory left, Memory right, string key, SortOrder order)
    {
        var column = key switch
        {
            TypeKey => string.CompareOrdinal(left.Type.ToString(), right.Type.ToString()),
            CreatedKey => right.CreatedAt.CompareTo(left.CreatedAt),
            _ => right.UpdatedAt.CompareTo(left.UpdatedAt),
        };
        if (column != 0) return order == SortOrder.Descending ? -column : column;

        var byUpdated = right.UpdatedAt.CompareTo(left.UpdatedAt);
        if (byUpdated != 0) return byUpdated;

        var byCreated = right.CreatedAt.CompareTo(left.CreatedAt);
        if (byCreated != 0) return byCreated;

        return string.CompareOrdinal(left.Id.Value, right.Id.Value);
    }
}
