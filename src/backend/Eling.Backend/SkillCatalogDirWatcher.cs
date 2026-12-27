using System.IO;
using Eling.Core.Scope;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend;

/// <summary>
/// Watches the machine-global skill catalog (<c>~/.agents/skills</c>) and turns
/// on-disk changes — writes from any process, not just eling-mediated ones —
/// into SSE <c>"skills"</c> broadcasts after a full catalog rescan.
///
/// Rationale: the catalog is a shared folder; an external tool can drop a
/// skill into it at any time, and no eling API call runs in that process, so
/// the mutation-side notifier never fires. The dashboard owner is the only
/// process with SSE subscribers, so this watcher rides it the same way the
/// audit watcher rides the store files: a dirty flag per event (O(1), no
/// I/O, exceptions impossible) and a fixed-interval drain that clears the
/// flag BEFORE reconciling, so a write landing mid-scan re-sets the flag and
/// the next tick rescans — nothing is lost, and a burst of writes coalesces
/// into at most one scan per tick.
///
/// A rescan is the reconcile: the REST list reads the SQLite index, not the
/// disk, so a new external skill only becomes visible after
/// <see cref="ISkillCatalogScanner.ScanAsync"/> runs; the broadcast fires
/// after the scan on purpose. A scan failure is logged and the dirty flag is
/// re-armed, so the drain retries on the next tick even without a file event.
/// </summary>
public sealed class SkillCatalogDirWatcher : IDisposable
{
    /// <summary>The topic this watcher broadcasts on.</summary>
    public const string Topic = SkillChangeTopics.Skills;

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly ISkillCatalogScanner _skillCatalogScanner;
    private readonly MemoryChangeBroadcaster _memoryBroadcaster;
    private readonly Func<IReadOnlyList<string>> _rootsProvider;
    private readonly TimeSpan _interval;
    private readonly ILogger<SkillCatalogDirWatcher> _logger;
    private readonly List<FileSystemWatcher> _watchers = new();

    // All accesses go through Interlocked so the drain's clear-before-work is
    // atomic with respect to the event handlers' set. (Interlocked is used
    // instead of volatile+plain so the drain can atomically exchange.)
    private int _dirty;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _disposed;

    public SkillCatalogDirWatcher(
        ISkillCatalogScanner scanner,
        MemoryChangeBroadcaster broadcaster,
        string? skillsDirectory = null,
        TimeSpan? interval = null,
        ILogger<SkillCatalogDirWatcher>? logger = null)
        : this(scanner, broadcaster, () => [skillsDirectory ?? SkillCatalogPaths.SkillsDirectory], interval, logger)
    {
    }

    /// <summary>
    /// Multi-root form: every root returned by <paramref name="rootsProvider"/>
    /// is watched, but only the FIRST (the catalog) is ever created. A source
    /// root that does not exist is skipped - never created - and is picked up
    /// on a later start/scan when it appears.
    /// </summary>
    public SkillCatalogDirWatcher(
        ISkillCatalogScanner scanner,
        MemoryChangeBroadcaster broadcaster,
        Func<IReadOnlyList<string>> rootsProvider,
        TimeSpan? interval = null,
        ILogger<SkillCatalogDirWatcher>? logger = null)
    {
        _skillCatalogScanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _memoryBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        _rootsProvider = rootsProvider ?? throw new ArgumentNullException(nameof(rootsProvider));
        if (interval is { } value && value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The drain interval must be positive.");
        }
        _interval = interval ?? DefaultInterval;
        _logger = logger ?? NullLogger<SkillCatalogDirWatcher>.Instance;
    }

    /// <summary>
    /// Starts watching the catalog and draining the dirty flag. Idempotent; a
    /// disposed watcher cannot be restarted. Started by the dashboard owner
    /// only — peers own no SSE subscribers, so watching there would burn
    /// handles for nobody.
    /// </summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _started) return;

            var roots = _rootsProvider()
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (roots.Count == 0)
            {
                _logger.LogWarning("No skill source roots are configured; the catalog watcher is not running.");
                return;
            }

            // The catalog is the first root and the only folder Eling may
            // create. A source root is watched only when it already exists:
            // creating it would mutate another tool's config tree.
            try
            {
                Directory.CreateDirectory(roots[0]);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Could not create the skill catalog directory {Directory}; the catalog watcher is not running.",
                    roots[0]);
                return;
            }

            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                {
                    _logger.LogDebug("Skill source {Directory} is not present; not watching it.", root);
                    continue;
                }

                try
                {
                    // No Filter is set: the default matches everything (a skill
                    // root holds only skill folders, so there is nothing to exclude).
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.LastWrite
                            | NotifyFilters.FileName
                            | NotifyFilters.DirectoryName
                    };
                    watcher.Created += OnFileEvent;
                    watcher.Changed += OnFileEvent;
                    watcher.Deleted += OnFileEvent;
                    watcher.Renamed += OnFileEvent;
                    watcher.Error += OnWatcherError;
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Could not arm the skill source watcher on {Directory}; it is skipped.",
                        root);
                }
            }

            if (_watchers.Count == 0)
            {
                _logger.LogError("No skill source watcher could be armed; the catalog watcher is not running.");
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = Task.Run(() => DrainAsync(cts));
            _started = true;

            _logger.LogInformation(
                "Watching {Count} skill source folder(s) for changes.",
                _watchers.Count);
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) =>
        Interlocked.Exchange(ref _dirty, 1);

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        // A buffer overflow can drop events; the rescan is the reconcile, so
        // the only thing to do is flag the catalog dirty and let the drain
        // rescan in full.
        _logger.LogWarning(
            e.GetException(),
            "Skill catalog watcher error; flagging the catalog dirty for a full rescan.");
        Interlocked.Exchange(ref _dirty, 1);
    }

    private async Task DrainAsync(CancellationTokenSource cts)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
            {
                // Clear BEFORE work: a write landing mid-scan re-sets the
                // flag and the next tick rescans — nothing is lost.
                if (Interlocked.Exchange(ref _dirty, 0) == 0) continue;

                try
                {
                    await _skillCatalogScanner.ScanAsync().ConfigureAwait(false);
                    await _memoryBroadcaster.NotifyAsync(Topic).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Re-arm: a persistently failing scanner with no further
                    // disk events must not leave the index stale forever.
                    Interlocked.Exchange(ref _dirty, 1);
                    _logger.LogWarning(ex, "Skill catalog rescan failed; it will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Dispose cancelled the loop; the watcher stops with it.
            _logger.LogDebug("Skill catalog drain loop stopped (cancelled).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Skill catalog watcher loop stopped unexpectedly.");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var watcher in _watchers)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Created -= OnFileEvent;
                    watcher.Changed -= OnFileEvent;
                    watcher.Deleted -= OnFileEvent;
                    watcher.Renamed -= OnFileEvent;
                    watcher.Error -= OnWatcherError;
                    watcher.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to dispose a skill source watcher cleanly.");
                }
            }

            _watchers.Clear();

            try
            {
                _cts?.Cancel();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to cancel the skill catalog drain loop.");
            }

            try
            {
                _cts?.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to dispose the skill catalog drain token source.");
            }

            _cts = null;
        }
    }
}
