using System.Collections.Generic;
using Avalonia;

namespace Eling.Desktop.Models;

/// <summary>
/// One row of the Apiker module tree, flattened for a list: the depth drives
/// the indent, and the label carries the description in parentheses, exactly
/// as the dashboard tree shows it.
/// </summary>
public sealed class ApikerTreeRow
{
    public ApikerTreeRow(ApikerModuleNodeDto node, int depth)
    {
        Node = node;
        Depth = depth;
    }

    public ApikerModuleNodeDto Node { get; }

    public int Depth { get; }

    public string Id => Node.Id;

    public string Name => Node.Name;

    public string? Description => Node.Description;

    /// <summary>The tree row label: the name, with the description in parentheses when set.</summary>
    public string Label
    {
        get
        {
            var description = Node.Description?.Trim();
            return string.IsNullOrEmpty(description) ? Node.Name : $"{Node.Name} ({description})";
        }
    }

    public Thickness Indent => new(Depth * 14, 0, 0, 0);

    public bool HasDescription => !string.IsNullOrWhiteSpace(Node.Description);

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
            rows.Add(new ApikerTreeRow(node, depth));
            rows.AddRange(Flatten(node.Children, depth + 1));
        }

        return rows;
    }
}
