using System.Collections.Concurrent;
using System.Diagnostics;
using Eling.Core.Codebase;
using Eling.Core.Logging;
using Eling.Core.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Debounced background file watcher that keeps the codebase index fresh.
/// Registered on the dashboard owner of a real, non-excluded project
/// session, so it runs by default and there is no opt-out flag: the
/// registration gate in <c>DashboardServices</c> is the only control.
/// File events are batched for 1200ms and applied as a scoped incremental
/// index pass. Paths the indexer never covers (excluded dirs, outside the
/// root) are dropped at enqueue time so build output never pollutes the
/// index. A watcher buffer overflow triggers a full incremental rescan.
/// Failures are logged and never crash the host or block search.
/// </summary>
public sealed class CodebaseWatcherService : BackgroundService
{
    private static readonly TimeSpan DebounceWindow = TimeSpan.FromMilliseconds(1200);

    private readonly CodebaseIndexService _codebaseIndex;
    private readonly IMemoryChangeNotifier _memoryChangeNotifier;
    private readonly ILogger<CodebaseWatcherService>? _logger;
    private readonly RepeatLogLimiter _repeatLogLimit;
    private readonly ConcurrentQueue<string> _queue = new();
    private GitignoreFilter? _gitignoreFilter;
    private FileSystemWatcher? _watcher;
    private int _fullRescanRequested;

    // Published by the ExecuteAsync thread and read from other threads (the
    // status tool, the HTTP endpoint, tests). volatile is the cheap way to
    // declare that intent: it stops the JIT hoisting a read out of a polling
    // loop or caching it in a register. Worth being precise about why it is
    // not strictly required today — await is already a full memory barrier, so
    // a reader that awaits between reads, which is what every current caller
    // does, would be correct without it. It is here so a future tight polling
    // loop is too. A single-flag publish needs no Interlocked.
    private volatile bool _isActive;

    /// <summary>True while the watcher is actively raising events.</summary>
    public bool IsActive => _isActive;

    public CodebaseWatcherService(
        CodebaseIndexService svc,
        ILogger<CodebaseWatcherService>? logger = null,
        IMemoryChangeNotifier? notifier = null,
        TimeProvider? time = null)
    {
        _codebaseIndex = svc;
        _logger = logger;
        _memoryChangeNotifier = notifier ?? NullMemoryChangeNotifier.Instance;
        _repeatLogLimit = new RepeatLogLimiter(time);
    }

    /// <summary>
    /// An overflow means events were lost, so a full incremental rescan is
    /// always requested. The warning is rate-limited: a storm repeats one
    /// identical record and would drown out unrelated signals.
    /// </summary>
    internal static void HandleWatcherOverflow(
        ILogger? logger,
        RepeatLogLimiter limit,
        ref int rescanRequested,
        Exception exception)
    {
        if (limit.ShouldWarn("codebase"))
        {
            logger?.LogWarning(exception, "Codebase watcher buffer overflow; triggering full incremental rescan.");
        }
        else
        {
            logger?.LogDebug(exception, "Codebase watcher buffer overflow (repeat suppressed); a full incremental rescan is already queued.");
        }

        Interlocked.Exchange(ref rescanRequested, 1);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var root = _codebaseIndex.ProjectRoot;
        try
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 65536, // 64KB max buffer to reduce overflow during burst changes
            };
            _watcher.Created += (_, e) => Enqueue(e.FullPath, "created");
            _watcher.Changed += (_, e) => Enqueue(e.FullPath, "changed");
            _watcher.Deleted += (_, e) => Enqueue(e.FullPath, "deleted");
            _watcher.Renamed += (_, e) =>
            {
                Enqueue(e.OldFullPath, "renamed-from");
                Enqueue(e.FullPath, "renamed-to");
            };
            _watcher.Error += (_, e) => HandleWatcherOverflow(
                _logger, _repeatLogLimit, ref _fullRescanRequested, e.GetException());
            _watcher.EnableRaisingEvents = true;
            _isActive = true;
            _logger?.LogInformation("Codebase watcher active on {Root}.", root);
            var stats = await LogIndexStateAtStartupAsync(stoppingToken);
            if (stats is not null && stats.FileCount > 0)
            {
                await RunFullIncrementalPassAsync("startup catch-up", stoppingToken);
            }
            else if (!await InheritRepositoryIndexAsync(stoppingToken))
            {
                _logger?.LogInformation(
                    "Codebase index on {Root} is empty or uninitialized; skipping startup catch-up pass pending user consent.",
                    root);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Codebase watcher failed to start on {Root}.", root);
            return;
        }

        using var timer = new PeriodicTimer(DebounceWindow);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await DrainAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Host shutting down; watcher stops with it.
            _logger?.LogDebug("Codebase watcher loop stopped (host shutting down)");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Codebase watcher loop failed.");
        }
        finally
        {
            _isActive = false;
            _watcher?.Dispose();
            _watcher = null;
            _logger?.LogInformation("Codebase watcher stopped on {Root}.", root);
        }
    }

    /// <summary>
    /// Reports what the local index already holds when the watcher comes up.
    /// Returns the stats so the watcher can decide whether to run a catch-up
    /// pass (only when an index already exists) or stay idle until user consent.
    /// Never throws: a failure here must not reach the start-up catch below and
    /// take the watcher down.
    /// </summary>
    private async Task<CodebaseStats?> LogIndexStateAtStartupAsync(CancellationToken ct)
    {
        try
        {
            var stats = await _codebaseIndex.GetStatsAsync(ct);
            _logger?.LogInformation(
                "Codebase index state at watcher startup: files={Files} chunks={Chunks} lastIndexedAt={LastIndexedAt} dbPath={DbPath}.",
                stats.FileCount, stats.ChunkCount, stats.LastIndexedAt ?? "never", stats.DbPath);
            return stats;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex,
                "Codebase index state unreadable at watcher startup; the index needs a rebuild.");
            return null;
        }
    }

    private static bool IsGitignoreName(string rel) =>
        Path.GetFileName(rel.Replace('\\', '/')).Equals(".gitignore", StringComparison.Ordinal);

    private void Enqueue(string fullPath, string changeType = "changed")
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        string rel;
        try
        {
            rel = Path.GetRelativePath(_codebaseIndex.ProjectRoot, fullPath).Replace('\\', '/');
        }
        catch (ArgumentException ex)
        {
            // Only a cross-volume path (C:\ -> D:\) lands here. A stray event
            // from another drive is dropped, never indexed.
            _logger?.LogDebug(ex, "Dropped watcher event off the workspace volume: {Path}.", fullPath);
            return;
        }
        // Dropped when outside the root or under an excluded dir, so the
        // watcher batch can never index what a full pass would skip.
        if (CodebaseIndexService.IsSkippedPath(rel))
        {
            _logger?.LogDebug("Codebase watcher dropped {ChangeType} event for skipped path {Path}.", changeType, rel);
            return;
        }

        // Ignore directory modification timestamp changes. Directory timestamps change
        // whenever any child file is touched/created, but files already emit their own events.
        // Treating a directory path as changed causes the indexer to re-index all files under it!
        if (changeType == "changed" && Directory.Exists(fullPath))
        {
            _logger?.LogDebug("Codebase watcher ignored directory timestamp change: {Path}.", rel);
            return;
        }

        _logger?.LogDebug("Codebase watcher saw {ChangeType}: {Path}.", changeType, rel);
        _queue.Enqueue(rel);
    }

    private async Task DrainAsync(CancellationToken ct)
    {
        // Nothing queued and no rescan asked: skip the index check (it opens SQLite).
        if (_queue.IsEmpty && Volatile.Read(ref _fullRescanRequested) == 0) return;
        try
        {
            // If the index has never been created or approved, drop file changes.
            // The watcher only tracks changes for workspaces whose index already exists.
            if (!await _codebaseIndex.IsIndexInitializedAsync(ct))
            {
                if (Interlocked.Exchange(ref _fullRescanRequested, 0) == 1)
                {
                    while (_queue.TryDequeue(out _)) { }
                }
                if (_queue.Count > 0)
                {
                    _logger?.LogDebug(
                        "Codebase watcher skipped drain: index is uninitialized and awaiting user consent.");
                    while (_queue.TryDequeue(out _)) { }
                }
                return;
            }

            if (Interlocked.Exchange(ref _fullRescanRequested, 0) == 1)
            {
                while (_queue.TryDequeue(out _)) { }
                await RunFullIncrementalPassAsync("buffer overflow rescan", ct);
                return;
            }

            var batch = new HashSet<string>(StringComparer.Ordinal);
            while (_queue.TryDequeue(out var rel)) batch.Add(rel);
            if (batch.Count == 0) return;

            _logger?.LogDebug(
                "Codebase watcher drain: {Count} pending change(s): {Paths}.",
                batch.Count, string.Join(", ", batch));

            // Refresh ignore rules when a .gitignore itself changed, then
            // drop ignored paths: the batch must never index what a full
            // pass would skip.
            var gitignoreChanged = batch.Any(IsGitignoreName);
            if (_gitignoreFilter is null || gitignoreChanged)
                _gitignoreFilter = GitignoreFilter.Load(_codebaseIndex.ProjectRoot, _logger);
            var beforeIgnoreCount = batch.Count;
            batch.RemoveWhere(rel => _gitignoreFilter.IsIgnored(rel));
            if (beforeIgnoreCount != batch.Count)
            {
                _logger?.LogDebug(
                    "Codebase watcher .gitignore filtered out {Ignored} path(s).",
                    beforeIgnoreCount - batch.Count);
            }

            if (gitignoreChanged)
            {
                // Newly ignored rows live outside any scoped batch, so only
                // a full incremental pass can purge them. Hash-skipping keeps
                // it cheap: unchanged files are re-enumerated, not rewritten.
                await RunFullIncrementalPassAsync(".gitignore change", ct);
                return;
            }

            if (batch.Count == 0)
            {
                _logger?.LogInformation(
                    "Codebase watcher batch: all {Count} path(s) ignored by .gitignore.",
                    beforeIgnoreCount);
                return;
            }

            var swBatch = Stopwatch.StartNew();
            var batchResult = await _codebaseIndex.IndexAsync(full: false, pathPrefixes: batch.ToList(), ct: ct);
            swBatch.Stop();
            _logger?.LogInformation(
                "Codebase watcher batch indexed files={Files} chunks={Chunks} paths={Paths} tookMs={TookMs}.",
                batchResult.Files, batchResult.Chunks, batch.Count, swBatch.ElapsedMilliseconds);
            await _memoryChangeNotifier.NotifyAsync("codebase", ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Codebase watcher batch index failed.");
        }
    }

    /// <summary>
    /// Builds this workspace's index when it is a linked worktree of a
    /// repository whose index is already active. Returns true when the
    /// workspace inherited that state and built its own index.
    /// </summary>
    /// <remarks>
    /// The repository was indexed once, on purpose, and the worktree holds the
    /// same code — asking again would be a question with only one sensible
    /// answer. The worktree still gets its own index: one database per
    /// workspace root, exactly as every other workspace has.
    /// </remarks>
    private async Task<bool> InheritRepositoryIndexAsync(CancellationToken ct)
    {
        var decision = await WorktreeIndexPolicy.EvaluateAsync(_codebaseIndex.ProjectRoot, null, ct);
        if (!decision.Inherits) return false;

        _logger?.LogInformation(
            "Worktree {Worktree} inherits the active codebase index of {Repository}; building its own index.",
            _codebaseIndex.ProjectRoot, decision.RepositoryRoot);

        await RunFullIncrementalPassAsync("worktree index inheritance", ct);
        return true;
    }

    private async Task RunFullIncrementalPassAsync(string reason, CancellationToken ct)
    {
        try
        {
            _logger?.LogInformation("Codebase watcher {Reason}: starting full incremental pass on {Root}...", reason, _codebaseIndex.ProjectRoot);
            var sw = Stopwatch.StartNew();
            var result = await _codebaseIndex.IndexAsync(full: false, ct: ct);
            sw.Stop();

            _logger?.LogInformation(
                "Codebase watcher {Reason}: completed files={Files} chunks={Chunks} skipped={Skipped} deleted={Deleted} tookMs={TookMs}.",
                reason, result.Files, result.Chunks, result.Skipped, result.Deleted, sw.ElapsedMilliseconds);

            await _memoryChangeNotifier.NotifyAsync("codebase", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutting down.
            _logger?.LogDebug("Codebase watcher full incremental pass cancelled (host shutting down)");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Codebase watcher {Reason} failed.", reason);
        }
    }
}
