using CliWrap;
using CliWrap.Buffered;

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

    public async Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default)
    {
        var repositories = await _skillStoreConfig.ListAsync(ct);
        var refreshed = 0;
        var errors = new List<string>();
        foreach (var repository in repositories.Where(r => r.Enabled))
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

    private async Task RunGitAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_skillGitTimeout);

        BufferedCommandResult result;
        try
        {
            result = await Cli.Wrap("git")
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
