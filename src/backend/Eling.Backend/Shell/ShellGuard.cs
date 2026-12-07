using System.Text.Json;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Shell;

/// <summary>
/// The five ordered gates that stand in front of every shell execution. The
/// order is part of the contract: a weaker gate must never answer for a
/// stronger one, so an operator who disabled the tool learns nothing about a
/// command from its error, and a root-targeting command is refused as such
/// even when its working directory is also illegal.
/// </summary>
public sealed class ShellGuard
{
    private const string DefaultWorkingDirectory = ".";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ShellConfigStore _shellStore;
    private readonly ShellSessionRoot _shellRoot;
    private readonly ILogger? _logger;

    public ShellGuard(ShellConfigStore store, ShellSessionRoot sessionRoot, ILogger? logger)
    {
        _shellStore = store;
        _shellRoot = sessionRoot;
        _logger = logger;
    }

    /// <summary>
    /// Validates a command and its working directory, returning the resolved
    /// directory on success. No process is started here.
    /// </summary>
    /// <param name="enforceDirectoryBoundary">
    /// Whether the directory must sit inside the session workspace or an
    /// allowed directory. A new command always enforces it. Rerunning a job
    /// that was already accepted does not: its directory was checked against
    /// the session that created it, and the root of whichever session reruns
    /// it says nothing about that job. The directory must still exist, and
    /// every other gate still applies.
    /// </param>
    public ShellGuardResult Validate(string command, string workingDirectory, bool enforceDirectoryBoundary = true)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return Fail("command is required and must not be blank.", "invalid_argument");
        }

        var config = _shellStore.GetConfig();

        if (!config.Enabled)
        {
            return Fail("shell_execute is disabled. The user can enable it on the dashboard Shell page (shell-config.json).", "shell_disabled");
        }

        if (config.RootGuardrail)
        {
            var reason = RootProtectionGuardrail.BlockedReason(command);
            if (reason is not null)
            {
                _logger?.LogWarning("Shell refused a guardrail match: {Reason} {Command}", reason, command);
                return Fail("Command blocked by root-protection guardrail: destructive command targeting system root or disk volume.", "guardrail_violation");
            }
        }

        var blockedBy = FindBlockedPattern(config, command);
        if (blockedBy is not null)
        {
            _logger?.LogWarning("Shell refused a user-blocked pattern {Pattern}: {Command}", blockedBy, command);
            return Fail($"Command blocked by user policy: matches pattern '{blockedBy}'.", "command_blocked");
        }

        var workspaceRoot = Path.GetFullPath(_shellRoot.Root);
        if (!TryResolveDirectory(workspaceRoot, workingDirectory, out var directory, out var resolveError))
        {
            return Fail(resolveError, "invalid_argument");
        }

        if (!Directory.Exists(directory))
        {
            return Fail($"workingDirectory does not exist: {directory}", "not_found");
        }

        if (enforceDirectoryBoundary && config.RestrictToAllowedDirectories && !IsAllowedDirectory(config, workspaceRoot, directory))
        {
            _logger?.LogWarning("Shell refused a sandbox escape: {Directory}", directory);
            return Fail($"workingDirectory is outside the workspace root ({workspaceRoot}) and not in an allowed directory: {directory}", "sandbox_violation");
        }

        return new ShellGuardResult { Ok = true, Directory = directory };
    }

    /// <summary>The refusal envelope shared by both shell tools.</summary>
    public static string ErrorEnvelope(string message, string code)
        => JsonSerializer.Serialize(new { ok = false, error = message, code }, JsonOptions);

    private static ShellGuardResult Fail(string error, string code)
        => new() { Ok = false, Error = error, Code = code };

    private static string? FindBlockedPattern(ShellConfig config, string command)
    {
        foreach (var rule in config.BlockedCommands)
        {
            if (!rule.Enabled)
            {
                continue;
            }

            var pattern = rule.Pattern?.Trim();
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            // A fragment, not a word: 'rm -rf' must match inside a longer line.
            if (command.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return pattern;
            }
        }

        return null;
    }

    private bool TryResolveDirectory(string workspaceRoot, string workingDirectory, out string directory, out string error)
    {
        var requested = string.IsNullOrWhiteSpace(workingDirectory) ? DefaultWorkingDirectory : workingDirectory;
        try
        {
            directory = Path.GetFullPath(Path.IsPathRooted(requested)
                ? requested
                : Path.Combine(workspaceRoot, requested));
            error = "";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _logger?.LogWarning(ex, "Shell received an invalid workingDirectory: {Directory}", requested);
            directory = "";
            error = $"workingDirectory is not a valid path: {requested}";
            return false;
        }
    }

    private bool IsAllowedDirectory(ShellConfig config, string workspaceRoot, string directory)
    {
        if (IsUnder(directory, workspaceRoot))
        {
            return true;
        }

        foreach (var rule in config.AllowedDirectories)
        {
            if (!rule.Enabled)
            {
                continue;
            }

            var path = rule.Path?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            string allowed;
            try
            {
                allowed = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                _logger?.LogWarning(ex, "Shell allowed-directory rule is not a valid path and was skipped: {Path}", path);
                continue;
            }

            if (IsUnder(directory, allowed))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Path containment on normalized paths. The trailing separator matters:
    /// without it, <c>/work/allowed-evil</c> would pass as a child of
    /// <c>/work/allowed</c>.
    /// </summary>
    private static bool IsUnder(string directory, string root)
    {
        var rootWithSeparator = Normalize(root);
        return Normalize(directory).StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A normalized path that always ends in exactly one separator.</summary>
    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + Path.DirectorySeparatorChar;
    }
}
