using System;
using System.Linq;

namespace Eling.Desktop.Formatting;

/// <summary>
/// Shortens a path inside a workspace. Text only: the workspace can be on another machine with
/// another system, so neither this machine's files nor its path rules say anything about it.
/// </summary>
public static class WorkspacePath
{
    /// <summary>The part below the workspace, or the path as it is when it does not clearly lie inside.</summary>
    public static string Shorten(string path, string? workspace)
    {
        if (string.IsNullOrEmpty(workspace)) return path;
        var isWindows = workspace.StartsWith(@"\\", StringComparison.Ordinal) || (workspace.Length > 1 && workspace[1] == ':');
        char[] separators = isWindows ? ['\\', '/'] : ['/'];
        var root = workspace.TrimEnd(separators);
        if (root.Length == 0 || path.Length <= root.Length + 1 || !separators.Contains(path[root.Length])) return path;

        var isInside = isWindows
            ? path[..root.Length].Replace('/', '\\').Equals(root.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)
            : path.StartsWith(root, StringComparison.Ordinal);
        var rest = path[(root.Length + 1)..];
        // ".." can lead out again, and an empty first part would make the rest read as an absolute path.
        return isInside && !separators.Contains(rest[0]) && !rest.Split(separators).Contains("..") ? rest : path;
    }
}
