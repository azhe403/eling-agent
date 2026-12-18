using CliWrap;
using CliWrap.Buffered;

using Eling.Core.Scope;

namespace Eling.Core.Skill.Store;

/// <summary>
/// Fetches each enabled store repository into
/// <c>&lt;dataDir&gt;/skill-store/&lt;key&gt;</c> with git (argument list only, no
/// shell). Read-only against the remote: never pushes, never opens a PR, never
/// stores credentials. A failed fetch keeps the previous snapshot.
/// </summary>
public sealed class SkillStoreService : ISkillStoreService
{
    private readonly SkillStoreConfigStore _skillStoreConfig;
    private readonly TimeSpan _skillGitTimeout;

    public SkillStoreService(SkillStoreConfigStore config, TimeSpan? gitTimeout = null)
    {
        _skillStoreConfig = config ?? throw new ArgumentNullException(nameof(config));
        _skillGitTimeout = gitTimeout ?? TimeSpan.FromMinutes(2);
    }

    public Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default)
        => SyncCoreAsync(repository => repository.Enabled, ct);

    public Task<SkillStoreSyncReport> SyncAutoAsync(CancellationToken ct = default)
        => SyncCoreAsync(repository => repository.Enabled && repository.AutoSync, ct);

    private async Task<SkillStoreSyncReport> SyncCoreAsync(
        Func<SkillStoreRepository, bool> shouldSync, CancellationToken ct)
    {
        var repositories = await _skillStoreConfig.ListAsync(ct);
        var refreshed = 0;
        var errors = new List<string>();
        foreach (var repository in repositories.Where(shouldSync))
        {
            var cache = _skillStoreConfig.ResolveCachePath(repository.Key);
            try
            {
                await FetchAsync(repository, cache, ct);
                refreshed++;
            }
            catch (SkillStoreFetchException ex)
            {
                errors.Add($"{repository.Key}: {ex.Message}");
            }
        }

        return new SkillStoreSyncReport(refreshed, errors.Count, errors);
    }

    public string ResolveCachePath(string repoKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoKey);
        return _skillStoreConfig.ResolveCachePath(repoKey);
    }

    public async Task<int> ProbeAsync(SkillStoreRepository repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var cache = _skillStoreConfig.ResolveCachePath(repository.Key);
        await FetchAsync(repository, cache, ct);
        return Directory.EnumerateFiles(cache, "SKILL.md", SearchOption.AllDirectories).Count();
    }

    public async Task<string?> GetHeadCommitAsync(string repoKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoKey);
        var cache = _skillStoreConfig.ResolveCachePath(repoKey);
        if (!Directory.Exists(Path.Combine(cache, ".git")))
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_skillGitTimeout);
        try
        {
            var result = await IsolatedGit()
                .WithArguments(new[] { "-C", cache, "rev-parse", "HEAD" })
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(timeout.Token);
            return result.ExitCode == 0 ? result.StandardOutput.Trim() : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<InstalledStoreSkill>> ListInstalledAsync(string? skillsDirectory = null, CancellationToken ct = default)
    {
        var root = skillsDirectory ?? SkillCatalogPaths.SkillsDirectory;
        if (!Directory.Exists(root))
        {
            return [];
        }

        var heads = new Dictionary<string, string?>(StringComparer.Ordinal);
        var installed = new List<InstalledStoreSkill>();
        foreach (var folder in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            var marker = SkillStoreMarkerFile.Read(folder);
            if (marker is null)
            {
                continue;
            }

            if (!heads.TryGetValue(marker.RepoKey, out var head))
            {
                head = await GetHeadCommitAsync(marker.RepoKey, ct);
                heads[marker.RepoKey] = head;
            }

            installed.Add(new InstalledStoreSkill(
                Path.GetFileName(folder),
                marker.RepoKey,
                marker.Commit,
                head,
                head is not null && !string.Equals(head, marker.Commit, StringComparison.Ordinal)));
        }

        return installed;
    }

    private async Task FetchAsync(SkillStoreRepository repository, string cache, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        if (Directory.Exists(Path.Combine(cache, ".git")))
        {
            var fetch = new List<string> { "-C", cache, "fetch", "--depth", "1", "origin" };
            if (!string.IsNullOrWhiteSpace(repository.Ref))
            {
                fetch.Add(repository.Ref);
            }

            await RunGitAsync(fetch, ct);
            await RunGitAsync(["-C", cache, "reset", "--hard", "FETCH_HEAD"], ct);
            return;
        }

        var clone = new List<string> { "clone", "--depth", "1" };
        if (!string.IsNullOrWhiteSpace(repository.Ref))
        {
            clone.Add("--branch");
            clone.Add(repository.Ref);
        }

        clone.Add(repository.Url);
        clone.Add(cache);
        await RunGitAsync(clone, ct);
    }

    /// <summary>
    /// The child git must answer for the cache repository it is pointed at
    /// with <c>-C</c>, never for a repository selected by the caller's
    /// environment: a git hook exports GIT_DIR, and a partial commit exports
    /// GIT_INDEX_FILE, so <c>reset --hard</c> would otherwise write the cache
    /// repo's tree into the outer repository's index. Every inherited GIT_*
    /// variable is cleared for the child process.
    /// </summary>
    private static Command IsolatedGit()
        => Cli.Wrap("git").WithEnvironmentVariables(env =>
        {
            foreach (var name in InheritedGitVariableNames())
            {
                env.Set(name, null);
            }
        });

    private static IEnumerable<string> InheritedGitVariableNames()
        => Environment.GetEnvironmentVariables().Keys
            .OfType<string>()
            .Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase));

    private async Task RunGitAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_skillGitTimeout);

        BufferedCommandResult result;
        try
        {
            result = await IsolatedGit()
                .WithArguments(arguments)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SkillStoreFetchException($"git timed out after {_skillGitTimeout.TotalSeconds:0}s.");
        }

        if (result.ExitCode != 0)
        {
            var firstLine = result.StandardError
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() ?? "git failed";
            throw new SkillStoreFetchException(firstLine);
        }
    }
}
