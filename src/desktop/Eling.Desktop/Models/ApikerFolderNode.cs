using System;
using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Models;

/// <summary>A folder of requests. Folders are only paths on the requests, so the tree is made from those.</summary>
public sealed class ApikerFolderNode
{
    private ApikerFolderNode(string name, string path)
    {
        Name = name;
        Path = path;
    }

    public string Name { get; }

    public string Path { get; }

    public List<ApikerFolderNode> Folders { get; } = [];

    public List<ApikerRequestRow> Requests { get; } = [];

    /// <summary>The requests in this folder and every folder below it.</summary>
    public int Total { get; private set; }

    /// <param name="requests">In the order the server sends them.</param>
    /// <param name="paths">Folders to show even when they are empty, in the order the server sends them.</param>
    public static ApikerFolderNode Build(IEnumerable<ApikerRequestRow> requests, IEnumerable<string> paths)
    {
        var root = new ApikerFolderNode("", "");
        foreach (var path in paths) root.Walk(path);
        foreach (var request in requests)
        {
            var trail = root.Walk(request.Request.Folder);
            foreach (var folder in trail) folder.Total++;
            trail[^1].Requests.Add(request);
        }

        return root;
    }

    /// <summary>A typed folder path without blank parts; null when nothing is left.</summary>
    public static string? CleanPath(string path)
    {
        var parts = Split(path);
        return parts.Length == 0 ? null : string.Join('/', parts);
    }

    private static string[] Split(string? path) =>
        (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>This folder and each one down to the path, made where missing.</summary>
    private List<ApikerFolderNode> Walk(string? path)
    {
        List<ApikerFolderNode> trail = [this];
        foreach (var name in Split(path))
        {
            var parent = trail[^1];
            var child = parent.Folders.FirstOrDefault(folder => folder.Name == name);
            if (child is null)
            {
                child = new ApikerFolderNode(name, parent.Path.Length == 0 ? name : $"{parent.Path}/{name}");
                parent.Folders.Add(child);
            }

            trail.Add(child);
        }

        return trail;
    }
}
