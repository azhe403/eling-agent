namespace Eling.Core.Apiker;

/// <summary>
/// Orders Apiker folder paths segment by segment, each segment case-insensitive, so
/// siblings read A-Z at every level and a parent sorts before its children. Used by
/// API responses only; stored folder paths are never rewritten.
/// </summary>
public static class ApikerFolderOrder
{
    /// <summary>The comparer for folder paths; null or blank is the root and sorts first.</summary>
    public static IComparer<string?> Comparer { get; } = Comparer<string?>.Create(Compare);

    /// <summary>Compares two folder paths. A tie in case falls back to ordinal, so the order is total.</summary>
    public static int Compare(string? left, string? right)
    {
        var a = Segments(left);
        var b = Segments(right);
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var order = string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
            if (order == 0) order = string.CompareOrdinal(a[i], b[i]);
            if (order != 0) return order;
        }
        return a.Length.CompareTo(b.Length);
    }

    private static string[] Segments(string? path) =>
        string.IsNullOrEmpty(path) ? [] : path.Split('/');
}
