using Eling.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace Eling.Core.FileSystem;

/// <summary>
/// Finds where a path really leads and refuses it when that is outside the workspace. Every existing
/// part is resolved: symbolic links, junctions and links whose target is missing. The workspace root
/// is resolved as well, so a workspace that is itself a link keeps working.
/// </summary>
public sealed class WorkspaceLinkGuard
{
    // The limit Linux uses; more than this is a loop.
    private const int MaxLinks = 40;

    private readonly string _root;
    private readonly string _realRoot;
    private readonly ILogger? _logger;

    public WorkspaceLinkGuard(string root, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _realRoot = ResolveLinks(_root);
        _logger = logger;
    }

    /// <summary>The real location of <paramref name="path"/>. The path itself does not have to exist.</summary>
    /// <exception cref="PathSandboxException">The real location is outside the workspace.</exception>
    public string Resolve(string path)
    {
        var real = ResolveLinks(Path.GetFullPath(path, _root));
        return WorkspacePath.IsInside(real, _realRoot) ? real : throw new PathSandboxException(real, _realRoot);
    }

    /// <summary>False when the path leads out of the workspace, or cannot be resolved at all.</summary>
    public bool Allows(string path)
    {
        try
        {
            return WorkspacePath.IsInside(ResolveLinks(Path.GetFullPath(path, _root)), _realRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogInformation(ex, "Not following {Path}: it cannot be resolved", path);
            return false;
        }
    }

    private static string ResolveLinks(string fullPath)
    {
        var current = Path.GetPathRoot(fullPath)!;
        var parts = new Stack<string>(Split(fullPath[current.Length..]).Reverse());
        var links = 0;
        while (parts.TryPop(out var part))
        {
            if (part == ".")
            {
                continue;
            }

            // Only a link target can still hold "..", and it counts from the real folder of the link.
            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, part);
            if (new FileInfo(next).LinkTarget is not { Length: > 0 } target)
            {
                current = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                throw new IOException($"Too many links while resolving '{fullPath}'.");
            }

            if (Path.IsPathRooted(target))
            {
                // Not GetFullPath on the whole target: that would drop ".." before the links in it are known.
                var root = Path.GetPathRoot(target)!;
                current = Path.GetPathRoot(Path.GetFullPath(root, current))!;
                target = target[root.Length..];
            }

            foreach (var targetPart in Split(target).Reverse())
            {
                parts.Push(targetPart);
            }
        }

        return current;
    }

    private static string[] Split(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
}
