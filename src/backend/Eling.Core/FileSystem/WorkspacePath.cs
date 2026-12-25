namespace Eling.Core.FileSystem;

/// <summary>
/// Compares folder paths the way the platform's file system does by convention: Windows and macOS
/// ignore case, Linux does not.
/// </summary>
public static class WorkspacePath
{
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>True when both name the same folder. Links are not followed.</summary>
    public static bool AreSame(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), Comparison);

    /// <summary>True when <paramref name="path"/> is the folder or lies in it. Links are not followed.</summary>
    public static bool IsInside(string path, string folder)
    {
        var root = Normalize(folder);
        var candidate = Normalize(path);
        return string.Equals(candidate, root, Comparison)
            || candidate.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, Comparison);
    }

    private static string Normalize(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
