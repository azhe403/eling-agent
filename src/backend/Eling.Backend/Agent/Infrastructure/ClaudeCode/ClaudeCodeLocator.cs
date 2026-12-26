using Eling.Core.FileSystem;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>Finds the Claude Code program and decides which files may be started as such.</summary>
public sealed class ClaudeCodeLocator(Func<string?> readPathVariable, Func<string> readHomeDirectory)
{
    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private static readonly string[] FileNames = OperatingSystem.IsWindows() ? ["claude.exe", "claude.cmd"] : ["claude"];

    private static readonly StringComparer FileNameComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly string ProjectPrograms = Path.Combine("node_modules", ".bin");

    /// <summary>Where the official installer puts the program, as it is shown to the user.</summary>
    public static readonly string InstalledPath = Path.Combine("~", ".local", "bin", FileNames[0]);

    public string HomeDirectory => readHomeDirectory();

    public string? PathVariable => readPathVariable();

    /// <summary>Another program from PATH, or null when there is none that can run.</summary>
    public string? FindTool(string name) =>
        PathDirectories().Select(directory => Path.Combine(directory, name)).FirstOrDefault(path => File.Exists(path) && IsExecutable(path));

    /// <summary>Called before every start, because the file can be gone or replaced since the last one.</summary>
    /// <param name="programPath">The user's choice, which is never replaced by a search; null or empty searches.</param>
    /// <param name="workspace">The folder of the chat. The search skips it, because a repository could bring its own program.</param>
    public ClaudeCodeProgram Resolve(string? programPath, string? workspace = null)
    {
        if (!string.IsNullOrWhiteSpace(programPath))
        {
            return FindProblem(programPath) is { } problem
                ? new ClaudeCodeProgram(null, problem)
                : new ClaudeCodeProgram(programPath, null);
        }

        var candidates = SearchDirectories()
            .SelectMany(directory => FileNames.Select(name => Path.Combine(directory, name)))
            .Where(path => FindProblem(path) is null && IsExecutable(path))
            .ToList();
        if (candidates.Find(path => workspace is null || !IsInside(path, workspace)) is { } found)
        {
            return new ClaudeCodeProgram(found, null);
        }

        return new ClaudeCodeProgram(null, candidates.Count > 0
            ? "Claude Code was found only inside the folder of this chat, and is not started from there. Set the path of the program under Chat providers."
            : "Claude Code was not found. Install it, or set the path of the program.");
    }

    /// <summary>Why this path must not be started, or null when it may.</summary>
    public static string? FindProblem(string programPath)
    {
        if (!Path.IsPathFullyQualified(programPath))
        {
            return "The program path must be absolute.";
        }

        if (!FileNames.Contains(Path.GetFileName(programPath), FileNameComparer))
        {
            return $"The program path must end in {string.Join(" or ", FileNames)}.";
        }

        return File.Exists(programPath) ? null : $"There is no program at {programPath}.";
    }

    private IEnumerable<string> SearchDirectories() =>
        // A backend started from the desktop often does not have this folder in its PATH.
        PathDirectories().Append(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(readHomeDirectory(), ".local", "bin"))));

    /// <summary>A relative entry would depend on the current folder, which can be a repository.</summary>
    private IEnumerable<string> PathDirectories() =>
        (readPathVariable() ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)))
            // Package managers put this folder of a project in the PATH of its scripts.
            .Where(directory => !directory.EndsWith(Path.DirectorySeparatorChar + ProjectPrograms, StringComparison.OrdinalIgnoreCase));

    /// <summary>A file that cannot run would hide the real program later in the search.</summary>
    private static bool IsExecutable(string path) =>
        OperatingSystem.IsWindows()
        || (File.GetUnixFileMode(File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path) & AnyExecute) != 0;

    /// <summary>By its written path, which the repository controls, and by where its links lead.</summary>
    private static bool IsInside(string path, string workspace) =>
        WorkspacePath.IsInside(path, Path.GetFullPath(workspace)) || new WorkspaceLinkGuard(workspace).Allows(path);
}
