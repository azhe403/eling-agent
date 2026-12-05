namespace Eling.Core.Apiker;

/// <summary>Folder paths of the Scratchpad: "/" nests, blank parts are dropped.</summary>
public static class ApikerScratchFolders
{
    /// <summary>The clean path, or null for the root.</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? null : string.Join('/', parts);
    }

    /// <summary>The path and every ancestor of it, outermost first.</summary>
    public static IEnumerable<string> WithAncestors(string path)
    {
        var parts = path.Split('/');
        for (var i = 1; i <= parts.Length; i++) yield return string.Join('/', parts.Take(i));
    }

    /// <summary>The stored folders plus every folder an entry already sits in.</summary>
    public static IReadOnlyList<string> All(ApikerSnapshot snapshot) =>
        [.. (snapshot.ScratchFolders ?? [])
            .Concat(snapshot.ScratchEntries.Select(e => e.Folder).OfType<string>())
            .SelectMany(p => WithAncestors(p))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase)];
}
