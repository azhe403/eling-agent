using System.Text.RegularExpressions;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Finds a command that reaches outside the workspace, which no pattern allows. It reads the text only,
/// so a link inside the workspace that points outside is not seen.
/// </summary>
public static partial class OutsideWorkspace
{
    public static bool IsReachedBy(IReadOnlyList<string> command, string workspace, ShellDialect dialect)
    {
        // Without a folder, cd goes home and "cd -" goes back to wherever the shell was.
        if (command[0] == "cd" && (command.Count == 1 || command[1] == "-"))
        {
            return true;
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        return command.Skip(1).SelectMany(Values).Any(value => IsOutside(value, root, dialect));
    }

    /// <summary>The argument, and a value attached to it as in --file=x or -fx.</summary>
    private static IEnumerable<string> Values(string argument)
    {
        yield return argument;
        var equals = argument.IndexOf('=');
        if (equals >= 0) yield return argument[(equals + 1)..];
        if (argument.Length > 2 && argument[0] == '-' && argument[1] != '-') yield return argument[2..];
    }

    private static bool IsOutside(string value, string root, ShellDialect dialect)
    {
        if (value.StartsWith('~') || value.Split('/', '\\').Contains("..") || value.Split('/', '\\').Any(CanExpandToParent))
        {
            return true;
        }

        if (!Path.IsPathRooted(value) || (dialect == ShellDialect.Cmd && CmdSwitch().IsMatch(value)))
        {
            return false;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return !string.Equals(full, root, comparison)
            && !full.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>A glob segment that starts with "." or "[" can match ".." and the shell expands it, so the text does not show it.</summary>
    private static bool CanExpandToParent(string segment) =>
        segment.Length > 0 && segment[0] is '.' or '[' && segment.IndexOfAny(['*', '?', '[']) >= 0;

    // Cmd switches are one letter (/s, /b, /d:x); a longer word such as /Users is a folder on the drive.
    [GeneratedRegex(@"^/[A-Za-z?](:.*)?$")]
    private static partial Regex CmdSwitch();
}
