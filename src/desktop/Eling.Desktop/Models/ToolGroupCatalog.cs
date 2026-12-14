using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Models;

/// <summary>
/// Display metadata for the MCP tool groups: the dashboard's order, titles and
/// one-line descriptions, plus a place for groups the backend adds later.
/// </summary>
public static class ToolGroupCatalog
{
    public static readonly string[] KnownOrder =
        ["memory", "codebase", "filesystem", "diagnostics", "database", "apiker"];

    public static string TitleOf(string group) => group switch
    {
        "memory" => "Memory Tools",
        "codebase" => "Codebase Tools",
        "filesystem" => "Filesystem Tools",
        "diagnostics" => "Diagnostics Tools",
        "database" => "Database Tools",
        "apiker" => "Apiker Tools",
        _ => group
    };

    public static string DescriptionOf(string group) => group switch
    {
        "memory" => "Recall, save, search, and maintenance operations.",
        "codebase" => "Indexing and full-text search over the workspace.",
        "filesystem" => "Sandboxed file and directory operations.",
        "diagnostics" => "Inspect Eling log files for diagnosis.",
        "database" => "Read-only SQL and Redis access to registered connections.",
        _ => ""
    };

    /// <summary>Known groups in the dashboard's order, then any extra group alphabetically.</summary>
    public static IEnumerable<string> Order(IEnumerable<string> groups)
    {
        var present = groups.ToHashSet(System.StringComparer.OrdinalIgnoreCase);
        foreach (var known in KnownOrder)
        {
            if (present.Remove(known)) yield return known;
        }

        foreach (var extra in present.OrderBy(group => group, System.StringComparer.OrdinalIgnoreCase))
        {
            yield return extra;
        }
    }
}
