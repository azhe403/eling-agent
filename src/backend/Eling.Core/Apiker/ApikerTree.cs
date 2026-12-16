namespace Eling.Core.Apiker;

/// <summary>
/// Parent/child rules for the Apiker module tree. A cycle or a depth above ten
/// is refused before a module is created or moved, so a malformed tree can
/// never be persisted.
/// </summary>
public static class ApikerTree
{
    private const int MaxDepth = 10;

    /// <summary>
    /// Refuses a self-parent, a parent inside the module's own subtree, and a
    /// move that would place any descendant deeper than <see cref="MaxDepth"/>.
    /// </summary>
    public static void ValidateParent(ApikerSnapshot snapshot, string moduleId, string? parentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        if (parentId is null) return;
        if (string.Equals(moduleId, parentId, StringComparison.Ordinal))
            throw new InvalidOperationException("a module cannot be its own parent");

        var byId = Index(snapshot);
        if (!byId.ContainsKey(parentId))
            throw new InvalidOperationException($"parent module '{parentId}' does not exist");
        if (Descendants(snapshot, moduleId).Contains(parentId, StringComparer.Ordinal))
            throw new InvalidOperationException("a module cannot be moved under its own descendant");

        var parentDepth = Depth(byId, parentId);
        var subtreeHeight = Height(byId, moduleId);
        if (parentDepth + subtreeHeight > MaxDepth)
            throw new InvalidOperationException($"module tree depth cannot exceed {MaxDepth}");
    }

    /// <summary>Transitive descendants of a module, in breadth-first order, never the module itself.</summary>
    public static IReadOnlyList<string> Descendants(ApikerSnapshot snapshot, string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        var children = snapshot.Modules
            .GroupBy(m => m.ParentId ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var result = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { moduleId };
        var queue = new Queue<string>();
        queue.Enqueue(moduleId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!children.TryGetValue(current, out var next)) continue;
            foreach (var child in next.OrderBy(m => m.SortOrder).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (!visited.Add(child.Id)) continue;
                result.Add(child.Id);
                queue.Enqueue(child.Id);
            }
        }

        return result;
    }

    /// <summary>Nested tree rows for the dashboard, roots first.</summary>
    public static IReadOnlyList<ApikerModuleNode> Build(ApikerSnapshot snapshot) =>
        Build(snapshot, null, null);

    /// <summary>
    /// Nested tree rows for the dashboard, roots first, siblings ordered in memory.
    /// <paramref name="sort"/> is a column key (<c>sortOrder</c> or <c>name</c>; unknown
    /// falls back to <c>sortOrder</c>); <paramref name="order"/> is <c>asc</c> or
    /// <c>desc</c> (anything else is <c>asc</c>). Read-only: the stored snapshot is
    /// never modified, and ties always break by name ascending.
    /// </summary>
    public static IReadOnlyList<ApikerModuleNode> Build(ApikerSnapshot snapshot, string? sort, string? order)
    {
        var children = snapshot.Modules
            .GroupBy(m => m.ParentId ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var sortKey = string.Equals(sort, "name", StringComparison.OrdinalIgnoreCase) ? "name" : "sortOrder";
        var descending = string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase);

        return BuildLevel(children, "", new HashSet<string>(StringComparer.Ordinal), sortKey, descending);
    }

    private static IReadOnlyList<ApikerModuleNode> BuildLevel(
        Dictionary<string, List<ApikerModule>> children,
        string parentKey,
        HashSet<string> visited,
        string sortKey,
        bool descending)
    {
        if (!children.TryGetValue(parentKey, out var level)) return [];

        var nodes = new List<ApikerModuleNode>();
        foreach (var module in SortSiblings(level, sortKey, descending))
        {
            if (!visited.Add(module.Id)) continue;
            nodes.Add(new ApikerModuleNode(
                module.Id,
                module.Name,
                module.ParentId,
                BuildLevel(children, module.Id, visited, sortKey, descending),
                module.Description));
        }
        return nodes;
    }

    private static IEnumerable<ApikerModule> SortSiblings(List<ApikerModule> level, string sortKey, bool descending)
    {
        if (sortKey == "name")
        {
            var named = level.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Name, StringComparer.Ordinal);
            return descending ? named.Reverse() : named;
        }

        // Tie-break always name A-Z, regardless of direction (sorting-standard).
        var ordered = descending ? level.OrderByDescending(m => m.SortOrder) : level.OrderBy(m => m.SortOrder);
        return ordered.ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Name, StringComparer.Ordinal);
    }

    private static Dictionary<string, ApikerModule> Index(ApikerSnapshot snapshot)
    {
        var index = new Dictionary<string, ApikerModule>(StringComparer.Ordinal);
        foreach (var module in snapshot.Modules) index[module.Id] = module;
        return index;
    }

    private static int Depth(Dictionary<string, ApikerModule> byId, string moduleId)
    {
        var depth = 1;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = byId[moduleId];
        while (current.ParentId is not null && seen.Add(current.Id) && byId.TryGetValue(current.ParentId, out var parent))
        {
            depth++;
            current = parent;
        }
        return depth;
    }

    private static int Height(Dictionary<string, ApikerModule> byId, string moduleId)
    {
        var height = 1;
        foreach (var module in byId.Values)
        {
            if (!string.Equals(module.ParentId, moduleId, StringComparison.Ordinal)) continue;
            height = Math.Max(height, 1 + Height(byId, module.Id));
        }
        return height;
    }
}
