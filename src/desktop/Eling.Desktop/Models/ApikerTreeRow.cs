using System;
using System.Collections.Generic;
using Avalonia;

namespace Eling.Desktop.Models;

/// <summary>
/// One row of the Apiker tree as the desktop list shows it: the Playground, a module, a folder or
/// a request. The depth drives the indent.
/// </summary>
public sealed class ApikerTreeRow
{
    public const string PlaygroundId = "playground";

    private ApikerTreeRow(ApikerRowKind kind, string id, string moduleId, int depth)
    {
        Kind = kind;
        Id = id;
        ModuleId = moduleId;
        Depth = depth;
    }

    public ApikerRowKind Kind { get; }

    /// <summary>The id of the module or request; a folder has its owner's id and its path.</summary>
    public string Id { get; }

    /// <summary>The module the row is or belongs to; empty in the Playground.</summary>
    public string ModuleId { get; }

    public int Depth { get; }

    /// <summary>The module this row stands for; null on every other row.</summary>
    public ApikerModuleNodeDto? Node { get; private init; }

    /// <summary>The request this row stands for; null on every other row.</summary>
    public ApikerRequestRow? Request { get; private init; }

    /// <summary>The path of a folder row, else empty.</summary>
    public string FolderPath { get; private init; } = "";

    /// <summary>How many requests a folder or the Playground holds.</summary>
    public int Count { get; private init; }

    public bool IsExpanded { get; private init; }

    public bool CanExpand { get; private init; }

    /// <summary>The last import of one of the module's sources failed.</summary>
    public bool HasImportError { get; private init; }

    /// <summary>Makes the menu of the row when it is opened.</summary>
    public Func<ApikerTreeRow, IReadOnlyList<ApikerMenuItem>>? MenuSource { get; set; }

    public IReadOnlyList<ApikerMenuItem> Menu => MenuSource?.Invoke(this) ?? [];

    public bool IsRequest => Kind == ApikerRowKind.Request;

    public bool IsModule => Kind == ApikerRowKind.Module;

    public bool IsFolder => Kind == ApikerRowKind.Folder;

    public bool IsPlayground => Kind == ApikerRowKind.Playground;

    public string Name => Kind switch
    {
        ApikerRowKind.Playground => "Playground",
        ApikerRowKind.Module => Node!.Name,
        ApikerRowKind.Folder => FolderPath[(FolderPath.LastIndexOf('/') + 1)..],
        _ => Request!.Name
    };

    /// <summary>A module's name with its description, or a request's name without the method its badge shows.</summary>
    public string Label
    {
        get
        {
            if (Request is not null) return Request.DisplayName;
            var description = Node?.Description?.Trim();
            return string.IsNullOrEmpty(description) ? Name : $"{Name} ({description})";
        }
    }

    public string Method => Request?.Method ?? "";

    public string MethodColor => Request?.MethodColor ?? "";

    public string MethodBackground => Request?.MethodBackground ?? "";

    public string MethodBorder => Request?.MethodBorder ?? "#00000000";

    public string PlaygroundText => $"Playground ({Count})";

    public Thickness Indent => new(Depth * 14, 0, 0, 0);

    public string MenuLabel => $"Actions for {Name}";

    public static ApikerTreeRow ForPlayground(int count, bool isExpanded) =>
        new(ApikerRowKind.Playground, PlaygroundId, "", 0) { Count = count, CanExpand = true, IsExpanded = isExpanded };

    public static ApikerTreeRow ForModule(ApikerModuleNodeDto node, int depth, bool canExpand = false, bool isExpanded = false, bool hasImportError = false) =>
        new(ApikerRowKind.Module, node.Id, node.Id, depth)
        {
            Node = node,
            CanExpand = canExpand,
            IsExpanded = isExpanded,
            HasImportError = hasImportError
        };

    public static ApikerTreeRow ForFolder(string moduleId, ApikerFolderNode folder, int depth, bool isExpanded) =>
        new(ApikerRowKind.Folder, FolderId(moduleId, folder.Path), moduleId, depth)
        {
            FolderPath = folder.Path,
            Count = folder.Total,
            CanExpand = true,
            IsExpanded = isExpanded
        };

    public static ApikerTreeRow ForRequest(ApikerRequestRow request, int depth) =>
        new(ApikerRowKind.Request, request.Id, request.Request.ModuleId, depth) { Request = request };

    public static string FolderId(string moduleId, string path) =>
        $"{(moduleId.Length == 0 ? PlaygroundId : moduleId)}:{path}";

    /// <summary>Both rows would look the same, so the one that is shown can stay.</summary>
    public bool Matches(ApikerTreeRow other) =>
        Kind == other.Kind
        && Id == other.Id
        && Depth == other.Depth
        && Count == other.Count
        && CanExpand == other.CanExpand
        && IsExpanded == other.IsExpanded
        && HasImportError == other.HasImportError
        && Label == other.Label
        && ReferenceEquals(Request, other.Request);

    /// <summary>Every module, parents before their children.</summary>
    public static IReadOnlyList<ApikerTreeRow> Flatten(IReadOnlyList<ApikerModuleNodeDto> nodes)
    {
        var rows = new List<ApikerTreeRow>();
        Add(nodes, 0);
        return rows;

        void Add(IReadOnlyList<ApikerModuleNodeDto> level, int depth)
        {
            foreach (var node in level)
            {
                rows.Add(ForModule(node, depth));
                Add(node.Children, depth + 1);
            }
        }
    }
}
