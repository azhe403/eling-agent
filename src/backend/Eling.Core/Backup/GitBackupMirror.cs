using CliWrap;
using CliWrap.Buffered;
using Eling.Core.Git;

namespace Eling.Core.Backup;

/// <summary>
/// The small git working copy the data backup lives in: clone once, then
/// export, commit, pull --rebase and push.
/// </summary>
/// <remarks>
/// The access token never touches the disk or the command line. It is handed
/// to git through an environment variable that an inline credential helper
/// reads, and every command runs with <c>GIT_TERMINAL_PROMPT=0</c> so a missing
/// credential fails fast instead of waiting for input. Output is scrubbed of
/// the token before it can reach a log or an API response.
/// </remarks>
public sealed class GitBackupMirror
{
    private const string TokenEnvironmentVariable = "ELING_BACKUP_TOKEN";
    private const string CredentialHelper =
        "!f() { echo username=x-access-token; echo \"password=$ELING_BACKUP_TOKEN\"; }; f";

    private readonly string _directory;
    private readonly string _remoteUrl;
    private readonly Func<string?> _tokenProvider;

    public GitBackupMirror(string directory, string remoteUrl, Func<string?> tokenProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteUrl);
        ArgumentNullException.ThrowIfNull(tokenProvider);

        _directory = Path.GetFullPath(directory);
        _remoteUrl = remoteUrl;
        _tokenProvider = tokenProvider;
    }

    public string DirectoryPath => _directory;

    /// <summary>
    /// Prepares the working copy (clone, or attach the configured remote)
    /// without syncing anything. Idempotent; <see cref="SyncAsync"/> calls it
    /// too, but a caller that writes files into the mirror first must call it
    /// before those writes, because clone needs a directory it can create.
    /// </summary>
    public async Task<GitSyncResult> EnsureAsync(CancellationToken cancellationToken = default)
    {
        var error = await EnsureRepositoryAsync(cancellationToken);
        return error is null
            ? new GitSyncResult(true, false, null, null)
            : new GitSyncResult(false, false, null, error);
    }

    /// <summary>
    /// Writes the working copy's pending changes as one commit, rebases onto
    /// the remote and pushes. A no-op when nothing changed and nothing is
    /// ahead.
    /// </summary>
    public async Task<GitSyncResult> SyncAsync(string commitMessage, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitMessage);

        var readinessError = await EnsureRepositoryAsync(cancellationToken);
        if (readinessError is not null)
        {
            return new GitSyncResult(false, false, null, readinessError);
        }

        var add = await RunAsync(["add", "-A"], cancellationToken);
        if (add.ExitCode != 0)
        {
            return Failure(add, "staging");
        }

        var status = await RunAsync(["status", "--porcelain"], cancellationToken);
        if (status.ExitCode != 0)
        {
            return Failure(status, "status");
        }

        if (!string.IsNullOrWhiteSpace(status.StandardOutput))
        {
            var commit = await RunAsync(["commit", "-m", commitMessage], cancellationToken);
            if (commit.ExitCode != 0)
            {
                return Failure(commit, "commit");
            }
        }

        var branch = await ReadBranchAsync(cancellationToken);
        if (branch is null)
        {
            return new GitSyncResult(false, false, null, "The backup mirror has no checked-out branch.");
        }

        var headExists = (await RunAsync(["rev-parse", "--verify", "HEAD"], cancellationToken)).ExitCode == 0;

        // Two attempts cover the ordinary race with another machine pushing
        // between our fetch and our push; a second rejection is reported.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var fetch = await RunAsync(["fetch", "origin"], cancellationToken);
            if (fetch.ExitCode != 0)
            {
                return Failure(fetch, "fetch");
            }

            var upstreamExists = (await RunAsync(
                ["rev-parse", "--verify", $"refs/remotes/origin/{branch}"],
                cancellationToken)).ExitCode == 0;

            if (!headExists)
            {
                if (!upstreamExists)
                {
                    // A fresh empty remote and an unchanged workspace: there is
                    // no HEAD to push, and that is not an error.
                    return new GitSyncResult(true, false, null, null);
                }

                // Safety net for a remote that gained history after Ensure:
                // adopt it instead of creating an unrelated root commit.
                var adopt = await RunAsync(["checkout", "-f", "-B", branch, $"origin/{branch}"], cancellationToken);
                if (adopt.ExitCode != 0)
                {
                    return Failure(adopt, "checkout");
                }

                headExists = true;
            }
            else if (upstreamExists)
            {
                var rebase = await RunAsync(["rebase", $"origin/{branch}"], cancellationToken);
                if (rebase.ExitCode != 0)
                {
                    await RunAsync(["rebase", "--abort"], CancellationToken.None);
                    return new GitSyncResult(
                        false,
                        false,
                        null,
                        "The backup remote has changes that conflict with this snapshot. Nothing was pushed. Run Restore to take in the remote's items, then back up again.");
                }
            }

            var push = await RunAsync(["push", "origin", $"HEAD:{branch}"], cancellationToken);
            if (push.ExitCode == 0)
            {
                var head = await RunAsync(["rev-parse", "HEAD"], cancellationToken);
                return new GitSyncResult(true, true, head.StandardOutput.Trim(), null);
            }

            if (attempt == 2)
            {
                return Failure(push, "push");
            }
        }

        return new GitSyncResult(false, false, null, "The backup push did not complete.");
    }

    /// <summary>
    /// Makes the working copy exactly what the remote holds now, cloning it
    /// first when needed. Commits that were never pushed are dropped: they are
    /// exports of the live stores, which the next sync writes again. Fails
    /// rather than leaving an older copy to be mistaken for the backup.
    /// </summary>
    public async Task<GitSyncResult> PullAsync(CancellationToken cancellationToken = default)
    {
        var readinessError = await EnsureRepositoryAsync(cancellationToken);
        if (readinessError is not null)
        {
            return new GitSyncResult(false, false, null, readinessError);
        }

        var branch = await ReadBranchAsync(cancellationToken);
        if (branch is null)
        {
            return new GitSyncResult(false, false, null, "The backup mirror has no checked-out branch.");
        }

        // --prune: after the remote URL changed, a branch only the old remote
        // had must not pass for the new one's.
        var fetch = await RunAsync(["fetch", "--prune", "origin"], cancellationToken);
        if (fetch.ExitCode != 0)
        {
            return Failure(fetch, "fetch");
        }

        var upstream = await RunAsync(
            ["rev-parse", "--verify", $"refs/remotes/origin/{branch}"],
            cancellationToken);
        if (upstream.ExitCode != 0)
        {
            return new GitSyncResult(false, false, null, $"The backup remote has no backup on branch '{branch}' yet.");
        }

        var checkout = await RunAsync(["checkout", "-f", "-B", branch, $"origin/{branch}"], cancellationToken);
        if (checkout.ExitCode != 0)
        {
            return Failure(checkout, "checkout");
        }

        // Files an interrupted export left behind are not part of the backup.
        var clean = await RunAsync(["clean", "-fd"], cancellationToken);
        return clean.ExitCode == 0
            ? new GitSyncResult(true, false, upstream.StandardOutput.Trim(), null)
            : Failure(clean, "clean");
    }

    /// <summary>The mirror's commits, newest first; empty when it is not a repository yet.</summary>
    public async Task<IReadOnlyList<GitCommitInfo>> LogAsync(int limit, CancellationToken cancellationToken = default)
    {
        if (!IsRepository())
        {
            return [];
        }

        var clamped = Math.Clamp(limit, 1, 100);
        var run = await RunAsync(
            ["log", $"-n{clamped}", "--pretty=format:%H%x1f%s%x1f%an%x1f%aI"],
            cancellationToken);
        if (run.ExitCode != 0)
        {
            return [];
        }

        var commits = new List<GitCommitInfo>();
        foreach (var line in run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\x1f');
            if (parts.Length < 4)
            {
                continue;
            }

            commits.Add(new GitCommitInfo(
                parts[0],
                parts[1],
                parts[2],
                DateTimeOffset.TryParse(parts[3], out var at) ? at : DateTimeOffset.MinValue));
        }

        return commits;
    }

    /// <summary>True when the mirror directory already holds a git repository.</summary>
    public bool IsRepository() => Directory.Exists(Path.Combine(_directory, ".git"));

    /// <summary>
    /// Prepares the mirror: clone when absent, otherwise keep it attached to
    /// the configured remote. Returns null on success, an error message
    /// otherwise.
    /// </summary>
    private async Task<string?> EnsureRepositoryAsync(CancellationToken cancellationToken)
    {
        if (!IsRepository())
        {
            var parent = Path.GetDirectoryName(_directory);
            if (string.IsNullOrEmpty(parent))
            {
                return $"The backup mirror path has no parent directory: {_directory}";
            }

            Directory.CreateDirectory(parent);

            if (Directory.Exists(_directory) && Directory.EnumerateFileSystemEntries(_directory).Any())
            {
                return $"The backup mirror directory is not empty and is not a git repository: {_directory}";
            }

            var clone = await RunAtAsync(
                parent,
                ["clone", "--origin", "origin", _remoteUrl, _directory],
                cancellationToken);

            if (clone.ExitCode != 0)
            {
                // Cloning an empty remote succeeds, so a failure is a real one
                // (no access, wrong URL, offline). Starting a repository here
                // instead would look like a backup that holds nothing.
                return Failure(clone, "clone").Error;
            }
        }

        var setUrl = await RunAsync(["remote", "set-url", "origin", _remoteUrl], cancellationToken);
        if (setUrl.ExitCode != 0)
        {
            var addRemote = await RunAsync(["remote", "add", "origin", _remoteUrl], cancellationToken);
            if (addRemote.ExitCode != 0)
            {
                return Failure(addRemote, "remote").Error;
            }
        }

        // A mirror must not depend on machine-global git settings: no CRLF
        // rewriting of the LF snapshot, no signing key blocking a commit.
        var config = new[]
        {
            new[] { "config", "user.name", "Eling Backup" },
            new[] { "config", "user.email", "eling@localhost" },
            new[] { "config", "core.autocrlf", "false" },
            new[] { "config", "commit.gpgsign", "false" },
        };
        foreach (var arguments in config)
        {
            var run = await RunAsync(arguments, cancellationToken);
            if (run.ExitCode != 0)
            {
                return Failure(run, "config").Error;
            }
        }

        // A mirror with no commit yet but a remote that already has history
        // (another machine backed up first) must start from that history, or
        // its first commit would be an unrelated root.
        var headExists = (await RunAsync(["rev-parse", "--verify", "HEAD"], cancellationToken)).ExitCode == 0;
        if (!headExists)
        {
            var branch = await ReadBranchAsync(cancellationToken);
            var fetch = await RunAsync(["fetch", "origin"], cancellationToken);
            if (branch is not null && fetch.ExitCode == 0)
            {
                var upstream = await RunAsync(
                    ["rev-parse", "--verify", $"refs/remotes/origin/{branch}"],
                    cancellationToken);
                if (upstream.ExitCode == 0)
                {
                    // -f: the exported snapshot may already sit in the working
                    // tree as untracked files; the next export rewrites them.
                    var adopt = await RunAsync(["checkout", "-f", "-B", branch, $"origin/{branch}"], cancellationToken);
                    if (adopt.ExitCode != 0)
                    {
                        return Failure(adopt, "checkout").Error;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The checked-out branch name. symbolic-ref answers for an unborn branch
    /// too (a fresh clone of an empty remote has no HEAD commit yet).
    /// </summary>
    private async Task<string?> ReadBranchAsync(CancellationToken cancellationToken)
    {
        var symbolic = await RunAsync(["symbolic-ref", "--short", "HEAD"], cancellationToken);
        if (symbolic.ExitCode == 0)
        {
            var name = symbolic.StandardOutput.Trim();
            if (name.Length > 0)
            {
                return name;
            }
        }

        var run = await RunAsync(["rev-parse", "--abbrev-ref", "HEAD"], cancellationToken);
        if (run.ExitCode != 0)
        {
            return null;
        }

        var branch = run.StandardOutput.Trim();
        return branch.Length == 0 || branch == "HEAD" ? null : branch;
    }

    private Task<GitRun> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        => RunAtAsync(_directory, arguments, cancellationToken);

    private async Task<GitRun> RunAtAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var token = _tokenProvider();
        var hasToken = !string.IsNullOrEmpty(token);

        var fullArguments = new List<string>();
        if (hasToken)
        {
            fullArguments.Add("-c");
            fullArguments.Add("credential.helper=" + CredentialHelper);
            fullArguments.Add("-c");
            fullArguments.Add("credential.useHttpPath=true");
        }

        fullArguments.AddRange(arguments);

        var command = Cli.Wrap("git")
            .WithArguments(fullArguments)
            .WithWorkingDirectory(workingDirectory)
            .WithEnvironmentVariables(environment =>
            {
                environment.ClearInheritedGitRepository();
                environment.Set("GIT_TERMINAL_PROMPT", "0");
                if (hasToken)
                {
                    environment.Set(TokenEnvironmentVariable, token!);
                }
            })
            .WithValidation(CommandResultValidation.None);

        var result = await command.ExecuteBufferedAsync(cancellationToken);
        return new GitRun(
            result.ExitCode,
            Scrub(result.StandardOutput, token),
            Scrub(result.StandardError, token));
    }

    private static string Scrub(string text, string? token)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(text))
        {
            return text;
        }

        return text.Replace(token, "***", StringComparison.Ordinal);
    }

    private static GitSyncResult Failure(GitRun run, string step)
    {
        var detail = run.StandardError.Trim();
        if (detail.Length == 0)
        {
            detail = run.StandardOutput.Trim();
        }

        if (detail.Length > 400)
        {
            detail = detail[..400];
        }

        if (detail.Contains("could not read Username", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase))
        {
            return new GitSyncResult(
                false,
                false,
                null,
                "The backup remote asked for credentials. Add an access token in Settings > Data backup (or set ELING_DATA_BACKUP_TOKEN). " + detail);
        }

        return new GitSyncResult(
            false,
            false,
            null,
            detail.Length == 0
                ? $"git {step} failed with exit code {run.ExitCode}."
                : $"git {step} failed ({run.ExitCode}): {detail}");
    }

    private sealed record GitRun(
        int ExitCode,
        string StandardOutput,
        string StandardError);
}
