using System.Collections.Generic;
using Avalonia;

namespace Eling.Desktop.Models;

/// <summary>
/// One row of the Apiker tree as the desktop list shows it: a module, or a
/// request nested under the selected module (the dashboard puts requests inside
/// their module too). The depth drives the indent, and a module's label carries
/// the description in parentheses.
/// </summary>
public sealed class ApikerTreeRow
{
    private ApikerTreeRow(ApikerModuleNodeDto? node, ApikerRequestRow? request, int depth)
    {
        Node = node;
        Request = request;
        Depth = depth;
    }

    /// <summary>The module this row stands for; null on a request row.</summary>
    public ApikerModuleNodeDto? Node { get; }

    /// <summary>The request this row stands for; null on a module row.</summary>
    public ApikerRequestRow? Request { get; }

    public int Depth { get; }

    public bool IsRequest => Request is not null;

    /// <summary>The module's expand state; only a module row with children uses it.</summary>
    public bool IsExpanded { get; set; }

    /// <summary>True when the row can be expanded: the selected module with requests.</summary>
    public bool CanExpand { get; set; }

    public string Chevron => !CanExpand ? "" : IsExpanded ? "▾" : "▸";

    public string Id => Node?.Id ?? Request?.Id ?? "";

    public string Name => Node?.Name ?? Request?.Name ?? "";

    public string Method => Request?.Method ?? "";

    public string MethodColor => Request?.MethodColor ?? "";

    public string MethodBackground => Request?.MethodBackground ?? "";

    /// <summary>
    /// The row label: a module's name with the description in parentheses when
    /// set, or a request's name without the method prefix its badge shows.
    /// </summary>
    public string Label
    {
        get
        {
            if (Request is not null) return Request.DisplayName;
            var description = Node?.Description?.Trim();
            if (string.IsNullOrEmpty(description)) return Node?.Name ?? "";
            return $"{Node!.Name} ({description})";
        }
    }

    public Thickness Indent => new(Depth * 14, 0, 0, 0);

    public bool HasDescription => !string.IsNullOrWhiteSpace(Node?.Description);

    public static ApikerTreeRow ForModule(ApikerModuleNodeDto node, int depth) => new(node, null, depth);

    public static ApikerTreeRow ForRequest(ApikerRequestRow request, int depth) => new(null, request, depth);

    /// <summary>
    /// Depth-first flattening, parents before their children, so a list shows
    /// the tree in reading order.
    /// </summary>
    public static IReadOnlyList<ApikerTreeRow> Flatten(IReadOnlyList<ApikerModuleNodeDto> nodes) =>
        Flatten(nodes, 0);

    private static List<ApikerTreeRow> Flatten(IReadOnlyList<ApikerModuleNodeDto> nodes, int depth)
    {
        var rows = new List<ApikerTreeRow>();
        foreach (var node in nodes)
        {
            rows.Add(ForModule(node, depth));
            rows.AddRange(Flatten(node.Children, depth + 1));
        }

        return rows;
    }
}
