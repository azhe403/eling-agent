using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Eling.Core.FileSystem;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Core.Codebase;

public sealed class CodebaseIndexService
{
    private static readonly string[] SkipDirs = [".git", ".eling", ".agents", "bin", "obj", "node_modules", ".next", "dist", "build", "out", ".turbo", ".vercel", ".artifacts", ".bin-opencode", ".opencode", ".openchamber", ".bin"];

    // Local build-output roots (".bin-test*", ".bin-dev*", ".bin-hook*", ...).
    // They are never source, and one of them can carry a trailing space in its
    // name, which Windows cannot open; walking into them only floods the log.
    private static bool IsLocalBuildOutputDir(string segment) =>
        segment.StartsWith(".bin", StringComparison.OrdinalIgnoreCase);
    private const long MaxBytes = 512 * 1024;

    private readonly string _projectRoot;
    private readonly ICodebaseIndex _codebaseIndex;
    private readonly ILogger<CodebaseIndexService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Set when a directory could not be enumerated, which makes the pass in
    /// flight's file list incomplete. Written and read only under
    /// <see cref="_gate"/>, so no further synchronisation is needed.
    /// </summary>
    private bool _enumerationIncomplete;

    public CodebaseIndexService(
        string projectRoot,
        ICodebaseIndex index,
        ILogger<CodebaseIndexService>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
        _codebaseIndex = index;
        _logger = logger ?? NullLogger<CodebaseIndexService>.Instance;
    }

    public string ProjectRoot => _projectRoot;

    /// <summary>
    /// Where this service's own index lives. Exposed so a caller that only
    /// needs the path never opens the database to learn it: reading stats
    /// purely to echo a path can still fail on an index that has no schema
    /// yet, and no status response should go down for that.
    /// </summary>
    public string DbPath => _codebaseIndex.DbPath;

    /// <summary>
    /// <see cref="CodebaseIndexResult.Status"/> value returned instead of
    /// waiting when a pass is already in flight.
    /// </summary>
    public const string AlreadyRunningStatus = "already_indexing";

    /// <summary>
    /// True for workspace-relative paths the indexer never covers: anything
    /// under an excluded directory (mirrors the full-pass <c>SkipDirs</c>
    /// set) or outside the root. Single home so the file watcher and the
    /// indexer agree on what "indexable" means.
    /// </summary>
    public static bool IsSkippedPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return true;
        var segments = relativePath
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments[0] == "..") return true;
        return segments.Any(s => SkipDirs.Contains(s, StringComparer.Ordinal) || IsLocalBuildOutputDir(s));
    }

    /// <summary>
    /// Metadata for an enumerated file, or null when it disappeared between
    /// enumeration and this read (a build or temp file deleted mid-scan). A
    /// vanished file is routine, not an error.
    /// </summary>
    internal static FileInfo? ExistingFile(string fullPath)
    {
        var info = new FileInfo(fullPath);
        try
        {
            _ = info.Length;
            return info;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>File content, or null when the file vanished after it was enumerated.</summary>
    internal static async Task<string?> ReadExistingAsync(string fullPath, CancellationToken ct)
    {
        try
        {
            return await File.ReadAllTextAsync(fullPath, ct);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Distinct, full-path project roots for a federated read. Falls back to
    /// this project when the caller passes nothing usable. Explicit roots are
    /// honored exactly as given — this project is not auto-added, otherwise
    /// selecting a sibling project would leak its counts into the result.
    /// </summary>
    private List<string> NormalizeRoots(IEnumerable<string>? projectRoots) =>
        (projectRoots ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() is { Count: > 0 } roots ? roots : [_projectRoot];

    public async Task<CodebaseStats> GetStatsAsync(CancellationToken ct = default)
    {
        return await _codebaseIndex.GetStatsAsync(ct);
    }

    /// <summary>
    /// True when the index exists on disk and holds at least one file.
    /// Indicates that the user has previously initialized/approved codebase indexing.
    /// </summary>
    public async Task<bool> IsIndexInitializedAsync(CancellationToken ct = default)
    {
        if (!File.Exists(DbPath)) return false;
        try
        {
            var stats = await GetStatsAsync(ct);
            return stats.FileCount > 0;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Index initialization probe failed for {DbPath}; treating index as uninitialized.", DbPath);
            return false;
        }
    }

    /// <summary>
    /// True when the index of <paramref name="projectRoot"/> exists on disk and
    /// holds at least one file — the same rule
    /// <see cref="IsIndexInitializedAsync"/> applies to this service's own root,
    /// asked about another root.
    /// </summary>
    /// <remarks>
    /// Read-only, and it never creates anything: a missing database means the
    /// root was never indexed. A worktree of an indexed repository asks this
    /// question about the main checkout before it builds its own index, so the
    /// two roots are answered by one rule rather than two.
    /// </remarks>
    public static async Task<bool> IsIndexInitializedAtAsync(string projectRoot, CancellationToken ct = default)
    {
        var dbPath = Scope.ElingPaths.ResolveCodebaseDbPath(projectRoot);
        if (!File.Exists(dbPath)) return false;
        try
        {
            using var index = new SqliteCodebaseIndex(dbPath, readOnly: true);
            var stats = await index.GetStatsAsync(ct);
            return stats.FileCount > 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An unreadable index is not an active one. The caller decides what
            // to do about it; this answer only has to be safe.
            return false;
        }
    }

    /// <summary>
    /// Aggregated stats over the given project roots, or this project when null
    /// — feeds the dashboard tiles so they follow the selected scope. Sums file
    /// and chunk counts, takes the newest <c>LastIndexedAt</c>, and returns the
    /// roots that actually contributed (missing/unreadable indexes are skipped,
    /// matching <see cref="GetRecentFilesAsync"/>).
    /// </summary>
    public async Task<CodebaseScopedStats> GetScopedStatsAsync(
        IEnumerable<string>? projectRoots = null,
        CancellationToken ct = default)
    {
        var roots = NormalizeRoots(projectRoots);

        var files = 0;
        var chunks = 0;
        string? newest = null;
        var counted = new List<string>();
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                CodebaseStats rootStats;
                if (string.Equals(root, _projectRoot, StringComparison.OrdinalIgnoreCase))
                {
                    rootStats = await _codebaseIndex.GetStatsAsync(ct);
                }
                else
                {
                    var dbPath = Scope.ElingPaths.ResolveCodebaseDbPath(root);
                    if (!File.Exists(dbPath)) continue;
                    using var index = new SqliteCodebaseIndex(dbPath, readOnly: true);
                    rootStats = await index.GetStatsAsync(ct);
                }

                files += rootStats.FileCount;
                chunks += rootStats.ChunkCount;
                counted.Add(root);
                if (!string.IsNullOrWhiteSpace(rootStats.LastIndexedAt)
                    && (newest is null || string.CompareOrdinal(rootStats.LastIndexedAt, newest) > 0))
                {
                    newest = rootStats.LastIndexedAt;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Stale, locked, or corrupt sibling index: skip, never throw —
                // but say so, or a dead sibling reads as an empty one.
                // Cancellation is excluded on purpose: these calls take the
                // caller's token, so swallowing it would keep walking every
                // remaining root after the caller already asked to stop.
                _logger.LogWarning(ex, "Skipped unreadable sibling index at {Root}.", root);
                continue;
            }
        }

        return new CodebaseScopedStats(files, chunks, newest, counted);
    }

    /// <param name="full">Rebuild every file instead of the changed ones.</param>
    /// <param name="pathPrefixes">Folders to index; null means the whole workspace.</param>
    /// <param name="ct">Stops the pass.</param>
    /// <param name="confineLinks">
    /// Leaves out, and removes from the index, everything reached through a link that leads out of
    /// the workspace. A folder link that stays inside is not walked: its files are indexed where they are.
    /// </param>
    public async Task<CodebaseIndexResult> IndexAsync(
        bool full = false,
        IReadOnlyList<string>? pathPrefixes = null,
        CancellationToken ct = default,
        bool confineLinks = false)
    {
        // Single-flight, non-blocking. WaitAsync(ct) here would park a second
        // caller for as long as the first pass runs — on a large workspace that
        // reads as a hung request with no way to tell. WaitAsync(0) turns it
        // away so the caller can report "already indexing" immediately.
        if (!await _gate.WaitAsync(0, ct))
        {
            _logger.LogWarning("Codebase index pass skipped: another pass is already running on {Root}.", _projectRoot);
            return new CodebaseIndexResult(
                0, 0, 0, 0,
                Scope.ElingPaths.ResolveCodebaseDbPath(_projectRoot),
                AlreadyRunningStatus);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await _codebaseIndex.EnsureCreatedAsync(ct);
            var scopes = NormalizeScopes(pathPrefixes);
            var ignores = GitignoreFilter.Load(_projectRoot, _logger);
            _enumerationIncomplete = false;
            var links = confineLinks ? new WorkspaceLinkGuard(_projectRoot, _logger) : null;
            var files = EnumerateFiles(scopes, ignores, links);
            int fc = 0, cc = 0, skipped = 0, deleted = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fullPath in files)
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(_projectRoot, fullPath).Replace('\\', '/');
                seen.Add(rel);
                var info = ExistingFile(fullPath);
                if (info is null)
                {
                    // Deleted between enumeration and the read (a build or temp
                    // file). Routine: drop it from seen so the stale sweep can
                    // purge its row, and move on.
                    seen.Remove(rel);
                    skipped++;
                    _logger.LogDebug("Skipping file {Path}: it disappeared during the scan.", rel);
                    continue;
                }
                if (info.Length > MaxBytes)
                {
                    _logger.LogDebug("Skipping file {Path}: size ({Bytes} bytes) exceeds limit ({MaxBytes} bytes).", rel, info.Length, MaxBytes);
                    skipped++;
                    continue;
                }
                var mtime = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds();
                var existing = full ? null : await _codebaseIndex.GetFileAsync(rel, ct);
                // Unchanged by size and mtime: skip the read and the hash.
                if (existing is not null && IsUnchangedByStat(existing, info, mtime)) { skipped++; continue; }
                if (IsBinary(fullPath))
                {
                    _logger.LogDebug("Skipping file {Path}: detected as binary content.", rel);
                    skipped++;
                    continue;
                }
                var content = await ReadExistingAsync(fullPath, ct);
                if (content is null)
                {
                    seen.Remove(rel);
                    skipped++;
                    _logger.LogDebug("Skipping file {Path}: it disappeared during the scan.", rel);
                    continue;
                }
                var hash = Hash(content);
                if (existing is not null && existing.Hash == hash && existing.MtimeUnix == mtime) { skipped++; continue; }
                var chunks = CodebaseChunker.Chunk(rel, content);
                await _codebaseIndex.ReplaceChunksAsync(rel, hash, mtime, info.Length, chunks, ct);
                _logger.LogDebug("Indexed file {Path}: {ChunkCount} chunk(s).", rel, chunks.Count);
                fc++; cc += chunks.Count;
            }

            // Sweep stale rows: only when indexing everything, or scoped to the same prefixes.
            // Gitignored rows are always purged: ignored content must not stay searchable.
            // Reload ignore rules right before the sweep: a .gitignore that was
            // updated (or only became visible) after enumeration started must
            // still drive purging. The `ignores` used during enumeration can be
            // stale, leaving now-ignored paths in `seen`.
            ignores = GitignoreFilter.Load(_projectRoot, _logger);

            var indexed = await _codebaseIndex.ListPathsAsync(ct);
            foreach (var dbPath in indexed)
            {
                // Gitignored rows are always purged first, even when a stale
                // ignore filter let them into `seen` during enumeration.
                if (ignores.IsIgnored(dbPath))
                {
                    _logger.LogDebug("Purging ignored file {Path} from codebase index.", dbPath);
                    await _codebaseIndex.DeleteFileAsync(dbPath, ct);
                    deleted++;
                    continue;
                }
                // Files still present in this pass are kept (hash-skip handles
                // unchanged content); `seen` is the proof of presence.
                if (seen.Contains(dbPath)) continue;
                var absolute = Path.GetFullPath(Path.Combine(_projectRoot, dbPath.Replace('/', Path.DirectorySeparatorChar)));
                if (links is not null && !links.Allows(absolute))
                {
                    _logger.LogDebug("Purging {Path} from codebase index: it leads out of the workspace.", dbPath);
                    await _codebaseIndex.DeleteFileAsync(dbPath, ct);
                    deleted++;
                    continue;
                }
                if (scopes is not null && !InScope(dbPath, scopes)) continue;
                // Deleting a row is only safe once the file is proven gone.
                // Being in the index but absent from this pass is not proof:
                // a directory that failed to enumerate leaves its files out of
                // `seen` while they are still on disk, and dropping their rows
                // silently deletes indexed content. Keep the row instead — a
                // stale row is cleaned up by the next clean pass, a wrongly
                // deleted one only comes back by re-indexing from scratch.
                if (File.Exists(absolute)) continue;
                if (_enumerationIncomplete) continue;
                _logger.LogDebug("Purging deleted file {Path} from codebase index.", dbPath);
                await _codebaseIndex.DeleteFileAsync(dbPath, ct);
                deleted++;
            }

            sw.Stop();
            _logger.LogInformation(
                "Codebase index pass completed on {Root}: files={Files} chunks={Chunks} skipped={Skipped} deleted={Deleted} full={Full} tookMs={TookMs}.",
                _projectRoot, fc, cc, skipped, deleted, full, sw.ElapsedMilliseconds);

            return new CodebaseIndexResult(fc, cc, skipped, deleted, _codebaseIndex.DbPath);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Hits a relaxation pass must reach before the next, looser pass is worth
    /// running.
    /// </summary>
    private const int MinHits = 3;

    /// <summary>
    /// Upper bound on sibling indexes read at once by a federated search. Each
    /// worker opens its own read-only DB and runs the FTS ladder, so this caps
    /// open file handles and disk contention rather than CPU.
    /// </summary>
    private const int MaxFederatedSearchConcurrency = 4;

    /// <summary>
    /// Searches this project's index. Relaxation walks the spec's ladder
    /// (§4.4) in order — Porter AND, Porter OR, trigram AND, trigram OR —
    /// stopping at the first pass that clears the threshold. Precision is spent
    /// before typo tolerance: reaching for trigram early lets fuzzy hits
    /// displace exact ones, and because the trigram AND pass scores generously
    /// it can clear the threshold on its own and skip the Porter OR pass
    /// entirely.
    /// </summary>
    public async Task<IReadOnlyList<CodebaseHit>> SearchAsync(
        string query,
        int limit = 20,
        string? pathPrefix = null,
        string? filePattern = null,
        string? pathContains = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<CodebaseHit>();
        var tokens = query.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('"', '\'', '*', '(', ')')).Where(t => t.Length > 0).ToArray();
        if (tokens.Length == 0) return Array.Empty<CodebaseHit>();

        string And(IEnumerable<string> ts) => string.Join(" AND ", ts.Select(t => $"\"{t}\""));
        string Or(IEnumerable<string> ts) => string.Join(" OR ", ts.Select(t => $"\"{t}\""));

        // A limit below the threshold could never satisfy it, so every query
        // would run all four passes to return a row or two.
        var minHits = Math.Min(MinHits, Math.Max(limit, 1));

        var porterAnd = await _codebaseIndex.SearchPorterAsync(And(tokens), limit, pathPrefix, filePattern, pathContains, ct);
        if (porterAnd.Count >= minHits)
        {
            _logger.LogDebug("Codebase search '{Query}': ladder step Porter AND satisfied with {Count} hit(s).", query, porterAnd.Count);
            return porterAnd;
        }

        var porter = Merge(porterAnd, await _codebaseIndex.SearchPorterAsync(Or(tokens), limit, pathPrefix, filePattern, pathContains, ct));
        if (porter.Count >= minHits)
        {
            _logger.LogDebug("Codebase search '{Query}': ladder step Porter OR satisfied with {Count} hit(s).", query, porter.Count);
            return porter.Take(limit).ToList();
        }

        var withTrigram = Merge(porter, await _codebaseIndex.SearchTrigramAsync(And(tokens), limit, pathPrefix, filePattern, pathContains, ct));
        if (withTrigram.Count >= minHits)
        {
            _logger.LogDebug("Codebase search '{Query}': ladder step Trigram AND satisfied with {Count} hit(s).", query, withTrigram.Count);
            return withTrigram.Take(limit).ToList();
        }

        var trigramOr = await _codebaseIndex.SearchTrigramAsync(Or(tokens), limit, pathPrefix, filePattern, pathContains, ct);
        var finalHits = Merge(withTrigram, trigramOr).Take(limit).ToList();
        _logger.LogDebug("Codebase search '{Query}': ladder step Trigram OR completed with {Count} hit(s).", query, finalHits.Count);
        return finalHits;
    }

    /// <summary>
    /// The outcome of one federated search: the merged, limit-trimmed hit list
    /// every caller shows, plus the complete match count of each root that
    /// produced hits, taken from the per-root FTS passes (which count the
    /// full matched set, not the trimmed page). Callers that need an honest
    /// "N of M matches" read M from here — summing only the roots whose hits
    /// survived the global Take made M grow with the page size.
    /// </summary>
    public sealed record FederatedSearchResult(
        IReadOnlyList<ScopedCodebaseHit> Hits,
        IReadOnlyDictionary<string, int> TotalByRoot);

    /// <summary>
    /// Federated search over this project plus the given sibling project roots
    /// ("all scope"). Each sibling DB is opened read-only: roots without an
    /// existing index file are skipped, per-project failures never fail the
    /// whole search, and every hit carries its owning project root.
    /// Local hits get a small locality bias so ties favor this project.
    /// </summary>
    public async Task<IReadOnlyList<ScopedCodebaseHit>> SearchAllAsync(
        string query,
        int limit = 20,
        IEnumerable<string>? projectRoots = null,
        string? pathPrefix = null,
        string? filePattern = null,
        string? pathContains = null,
        CancellationToken ct = default)
        => (await SearchAllWithTotalsAsync(query, limit, projectRoots, pathPrefix, filePattern, pathContains, ct)).Hits;

    /// <summary>
    /// <see cref="SearchAllAsync"/> with the per-root match totals the endpoint
    /// needs for a limit-independent totalHits. The per-root total is the
    /// largest TotalMatches any hit from that root carries — each hit is
    /// stamped with its pass's complete match count, so this survives the
    /// global Take that trims the hit list itself.
    /// </summary>
    public async Task<FederatedSearchResult> SearchAllWithTotalsAsync(
        string query,
        int limit = 20,
        IEnumerable<string>? projectRoots = null,
        string? pathPrefix = null,
        string? filePattern = null,
        string? pathContains = null,
        CancellationToken ct = default)
    {
        // Explicit roots are searched exactly as given — the caller's project
        // is NOT auto-added, otherwise selecting project B would also leak
        // hits from the current project. Callers that want "everything"
        // ("all" scope) must include the current root themselves.
        var roots = NormalizeRoots(projectRoots);
        _logger.LogDebug("Starting federated search for query '{Query}' across {Count} workspace roots.", query, roots.Count);

        var all = new ConcurrentBag<ScopedCodebaseHit>();
        // One workspace per worker, capped: each root runs the full four-pass
        // FTS ladder against its own DB file, and a search is read-only, so the
        // only shared resource is disk. Uncapped would let a machine indexing
        // dozens of workspaces open dozens of DBs at once and thrash the page
        // cache; serial is what made "all" take ~18s for six roots.
        var parallel = Math.Clamp(roots.Count, 1, MaxFederatedSearchConcurrency);
        await Parallel.ForEachAsync(
            roots,
            new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct },
            async (root, token) =>
            {
                try
                {
                    var local = string.Equals(root, _projectRoot, StringComparison.OrdinalIgnoreCase);
                    IReadOnlyList<CodebaseHit> hits;
                    if (local)
                    {
                        hits = await SearchAsync(query, limit, pathPrefix, filePattern, pathContains, token);
                    }
                    else
                    {
                        // Each worker owns its index for this search: the
                        // service holds no connection (OpenAsync opens per
                        // operation), so sibling reads never share state.
                        var dbPath = Scope.ElingPaths.ResolveCodebaseDbPath(root);
                        if (!File.Exists(dbPath))
                        {
                            _logger.LogDebug("Skipping workspace {Root} in federated search: index file not found at {DbPath}.", root, dbPath);
                            return;
                        }
                        using var index = new SqliteCodebaseIndex(dbPath, readOnly: true);
                        var svc = new CodebaseIndexService(root, index, _logger);
                        hits = await svc.SearchAsync(query, limit, pathPrefix, filePattern, pathContains, token);
                    }
                    var bias = local ? 1.1 : 1.0;
                    _logger.LogDebug("Searched workspace {Root} (local={IsLocal}): got {HitCount} hits.", root, local, hits.Count);
                    foreach (var h in hits)
                        all.Add(new ScopedCodebaseHit(root, h.Path, h.StartLine, h.EndLine, h.Content, h.Score * bias, h.TotalMatches));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Stale, locked, or corrupt sibling index: skip, never throw —
                    // but say so, or that project's hits silently vanish.
                    // Cancellation is excluded on purpose: these calls take the
                    // caller's token, so swallowing it would keep walking every
                    // remaining root after the caller already asked to stop.
                    _logger.LogWarning(ex, "Sibling search failed for {Root}; its hits are absent from this result.", root);
                }
            });
        // OrderByDescending is a stable sort, so equal scores keep the
        // completion-order-independence the serial version had: parallel
        // workers must never reorder the hit list.
        var merged = all.OrderByDescending(h => h.Score).Take(Math.Min(Math.Max(limit, 1), 20000)).ToList();
        // The totals come from the untrimmed bag, so roots whose hits all fell
        // below the Take still contribute what they matched.
        var totals = all
            .GroupBy(h => h.ProjectRoot, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(h => h.TotalMatches), StringComparer.OrdinalIgnoreCase);
        _logger.LogDebug("Federated search for '{Query}' completed across {RootCount} roots: {TotalHits} total hits returned.", query, roots.Count, merged.Count);
        return new FederatedSearchResult(merged, totals);
    }

    /// <summary>
    /// Most recently indexed files across the given project roots (or this
    /// project when null) — feeds the empty-search-box listing. Read-only,
    /// never throws for missing indexes.
    /// </summary>
    public async Task<IReadOnlyList<CodebaseFileSummary>> GetRecentFilesAsync(
        int limit = 20,
        IEnumerable<string>? projectRoots = null,
        CancellationToken ct = default)
    {
        var roots = NormalizeRoots(projectRoots);

        var all = new List<CodebaseFileSummary>();
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (string.Equals(root, _projectRoot, StringComparison.OrdinalIgnoreCase))
                {
                    all.AddRange((await _codebaseIndex.ListRecentFilesAsync(limit, ct))
                        .Select(f => new CodebaseFileSummary(root, f.Path, f.ChunkCount, f.LastIndexedAt)));
                }
                else
                {
                    var dbPath = Scope.ElingPaths.ResolveCodebaseDbPath(root);
                    if (!File.Exists(dbPath)) continue;
                    using var index = new SqliteCodebaseIndex(dbPath, readOnly: true);
                    all.AddRange((await index.ListRecentFilesAsync(limit, ct))
                        .Select(f => new CodebaseFileSummary(root, f.Path, f.ChunkCount, f.LastIndexedAt)));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Stale, locked, or corrupt sibling index: skip, never throw —
                // but say so, or a dead sibling reads as an empty one.
                // Cancellation is excluded on purpose: these calls take the
                // caller's token, so swallowing it would keep walking every
                // remaining root after the caller already asked to stop.
                _logger.LogWarning(ex, "Skipped unreadable sibling index at {Root} while listing recent files.", root);
                continue;
            }
        }
        return all.OrderByDescending(f => f.LastIndexedAt, StringComparer.Ordinal).Take(Math.Min(Math.Max(limit, 1), 20000)).ToList();
    }

    /// <summary>
    /// The outcome of one federated file search: the merged, limit-trimmed
    /// file list, plus the complete match count of each root that produced
    /// files — taken before the global row budget is applied, so a caller
    /// reporting "N of M matches" does not see M move with the page size.
    /// </summary>
    public sealed record FileSearchResult(
        IReadOnlyList<CodebaseFileSummary> Files,
        IReadOnlyDictionary<string, int> TotalByRoot);

    /// <summary>
    /// <see cref="SearchFilesAsync"/> with the per-root match totals the endpoint needs for
    /// a limit-independent totalHits. The per-root total is the largest TotalMatches any
    /// file from that root carries — each row is stamped with its root's complete match
    /// count.
    /// </summary>
    public async Task<FileSearchResult> SearchFilesWithTotalsAsync(
        string needle,
        int limit = 20,
        CodebaseFileMatch match = CodebaseFileMatch.Path,
        IEnumerable<string>? projectRoots = null,
        CancellationToken ct = default)
    {
        return await SearchFilesCoreAsync(needle, limit, match, projectRoots, ct);
    }

    public async Task<IReadOnlyList<CodebaseFileSummary>> SearchFilesAsync(
        string needle,
        int limit = 20,
        CodebaseFileMatch match = CodebaseFileMatch.Path,
        IEnumerable<string>? projectRoots = null,
        CancellationToken ct = default)
        => (await SearchFilesCoreAsync(needle, limit, match, projectRoots, ct)).Files;

    private async Task<FileSearchResult> SearchFilesCoreAsync(
        string needle,
        int limit,
        CodebaseFileMatch match,
        IEnumerable<string>? projectRoots,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(needle))
            return new FileSearchResult(
                Array.Empty<CodebaseFileSummary>(),
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
        var roots = NormalizeRoots(projectRoots);
        var capped = Math.Min(Math.Max(limit, 1), 20000);

        var all = new List<CodebaseFileSummary>();
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                IReadOnlyList<CodebaseFileEntry> files;
                if (string.Equals(root, _projectRoot, StringComparison.OrdinalIgnoreCase))
                {
                    files = await _codebaseIndex.SearchFilesAsync(needle, capped, match, ct);
                }
                else
                {
                    var dbPath = Scope.ElingPaths.ResolveCodebaseDbPath(root);
                    if (!File.Exists(dbPath)) continue;
                    using var index = new SqliteCodebaseIndex(dbPath, readOnly: true);
                    files = await index.SearchFilesAsync(needle, capped, match, ct);
                }
                all.AddRange(files.Select(f => new CodebaseFileSummary(root, f.Path, f.ChunkCount, f.LastIndexedAt, f.TotalMatches)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Stale, locked, or corrupt sibling index: skip, never throw —
                // but say so, or that workspace's files silently vanish.
                // Cancellation is excluded on purpose: these calls take the
                // caller's token, so swallowing it would keep walking every
                // remaining root after the caller already asked to stop.
                _logger.LogWarning(ex, "Skipped unreadable sibling index at {Root} while searching files.", root);
                continue;
            }
        }

        // Path order, then workspace: a file search is a list to scan, and the
        // same relative path can exist in two workspaces — the root breaks
        // the tie so the order stays total.
        var paged = all
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.ProjectRoot, StringComparer.Ordinal)
            .Take(capped)
            .ToList();
        // The totals come from the untrimmed list, so roots whose files fell
        // below the cap still contribute what they matched.
        var totals = all
            .GroupBy(f => f.ProjectRoot, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(f => f.TotalMatches), StringComparer.OrdinalIgnoreCase);
        return new FileSearchResult(paged, totals);
    }

    /// <summary>
    /// One indexed file with all of its chunks, resolved across the given
    /// project roots (or this project when null). Null when no root in scope
    /// carries the path.
    ///
    /// The first root that has the file wins rather than merging: the same
    /// relative path in two projects is two different files, and answering
    /// with one keeps a click in the result list pointing at a single
    /// document. Root order is the caller's, and "all" scope puts the local
    /// project first — the same precedence <see cref="SearchAllAsync"/> gives
    /// its locality bias.
    ///
    /// A file row with zero chunks is still a match: that is a file the indexer
    /// has a record of but no chunked content for, and the caller can say so
    /// instead of reporting the file as absent.
    /// </summary>
    public async Task<ScopedCodebaseFileDetail?> GetFileDetailAsync(
        string path,
        IEnumerable<string>? projectRoots = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var rel = path.Replace('\\', '/');
        var roots = NormalizeRoots(projectRoots);

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                CodebaseFileRecord? record;
                IReadOnlyList<CodebaseChunk> chunks;
                if (string.Equals(root, _projectRoot, StringComparison.OrdinalIgnoreCase))
                {
                    record = await _codebaseIndex.GetFileAsync(rel, ct);
                    chunks = record is null ? [] : await _codebaseIndex.ListChunksAsync(rel, ct);
                }
                else
                {
                    var dbPath = Scope.ElingPaths.ResolveCodebaseDbPath(root);
                    if (!File.Exists(dbPath)) continue;
                    using var index = new SqliteCodebaseIndex(dbPath, readOnly: true);
                    record = await index.GetFileAsync(rel, ct);
                    chunks = record is null ? [] : await index.ListChunksAsync(rel, ct);
                }

                if (record is not null) return new ScopedCodebaseFileDetail(root, rel, record.Size, record.LastIndexedAt, chunks);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Same stance as the federated reads above: a stale or locked
                // sibling index must not fail the whole lookup, but it must be
                // visible. Cancellation is excluded on purpose — it would
                // otherwise keep walking roots the caller already abandoned.
                _logger.LogWarning(ex, "Skipped unreadable sibling index at {Root} while reading {Path}.", root, rel);
            }
        }
        return null;
    }

    private static IReadOnlyList<CodebaseHit> Merge(IReadOnlyList<CodebaseHit> a, IReadOnlyList<CodebaseHit> b)
    {
        var byKey = new Dictionary<string, CodebaseHit>();
        foreach (var h in a.Concat(b))
        {
            var k = $"{h.Path}:{h.StartLine}";
            if (!byKey.TryGetValue(k, out var cur) || h.Score > cur.Score) byKey[k] = h;
        }
        return byKey.Values.OrderByDescending(h => h.Score).ToList();
    }

    private IEnumerable<string> EnumerateFiles(IReadOnlyList<string>? scopes, GitignoreFilter ignores, WorkspaceLinkGuard? links)
    {
        var roots = new List<string>();
        if (scopes is null || scopes.Count == 0)
        {
            roots.Add(_projectRoot);
        }
        else
        {
            foreach (var scope in scopes)
            {
                var absolute = Path.GetFullPath(Path.Combine(_projectRoot, scope.Replace('/', Path.DirectorySeparatorChar)));
                var scopeRel = Path.GetRelativePath(_projectRoot, absolute).Replace('\\', '/');
                // Defense in depth: a scope must never resolve outside the
                // workspace root, even if normalization missed something.
                if (scopeRel.StartsWith("..", StringComparison.Ordinal)) continue;
                if (links is not null && !links.Allows(absolute)) continue;
                if (File.Exists(absolute))
                {
                    if (!ignores.IsIgnored(scopeRel)) yield return absolute;
                }
                else if (Directory.Exists(absolute)) roots.Add(absolute);
            }
            if (roots.Count == 0) yield break;
        }

        var q = new Queue<string>(roots);
        while (q.Count > 0)
        {
            var dir = q.Dequeue();
            string[] subs = [], files = [];
            try { subs = Directory.GetDirectories(dir); files = Directory.GetFiles(dir); }
            catch (Exception ex)
            {
                // A directory that cannot be enumerated still yields a partial
                // file list, and the caller sweeps unseen rows — so this must be
                // loud, and must mark the pass incomplete: a silent skip here is
                // what turns into deleted index rows.
                _logger.LogWarning(ex, "Could not enumerate {Dir}; its files are missing from this pass.", dir);
                _enumerationIncomplete = true;
                continue;
            }
            foreach (var f in files)
            {
                // A worktree's .git is a FILE pointing at the main repository's
                // worktree directory, so the excluded-directory rule never sees
                // it. Git's own metadata is not code and never belongs in the
                // index.
                if (IsGitMetadataFile(f)) continue;
                if (links is not null && IsLink(f) && !links.Allows(f)) continue;
                var rel = Path.GetRelativePath(_projectRoot, f).Replace('\\', '/');
                if (!ignores.IsIgnored(rel)) yield return f;
            }
            foreach (var s in subs)
            {
                if (SkipDirs.Contains(Path.GetFileName(s))) continue;
                if (links is not null && IsLink(s)) continue;
                var rel = Path.GetRelativePath(_projectRoot, s).Replace('\\', '/');
                if (ignores.IsIgnored(rel)) continue;
                q.Enqueue(s);
            }
        }
    }

    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    /// <summary>
    /// True for git's own metadata file: the <c>.git</c> pointer of a linked
    /// worktree. The main checkout's <c>.git</c> is a directory and is already
    /// excluded as one.
    /// </summary>
    private static bool IsGitMetadataFile(string path) =>
        string.Equals(Path.GetFileName(path), ".git", StringComparison.Ordinal);

    private static IReadOnlyList<string>? NormalizeScopes(IReadOnlyList<string>? prefixes)
    {
        if (prefixes is null || prefixes.Count == 0) return null;
        var cleaned = new List<string>();
        foreach (var raw in prefixes)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var normalized = raw.Replace('\\', '/').Trim().Trim('/');
            if (normalized.Length == 0) continue;
            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => s == ".." || s == ".")) continue;
            if (Path.IsPathRooted(normalized)) continue;
            cleaned.Add(string.Join('/', segments));
        }
        cleaned = cleaned.Distinct(StringComparer.Ordinal).ToList();
        return cleaned.Count == 0 ? null : cleaned;
    }

    private static bool InScope(string relPath, IReadOnlyList<string> scopes)
        => scopes.Any(s => relPath.Equals(s, StringComparison.Ordinal) || relPath.StartsWith(s + "/", StringComparison.Ordinal));

    /// <summary>True when the row's size and mtime match and the file is at least 2 s older than the row's index time.</summary>
    private static bool IsUnchangedByStat(CodebaseFileRecord row, FileInfo info, long mtime)
    {
        if (row.Size != info.Length || row.MtimeUnix != mtime) return false;
        if (!DateTimeOffset.TryParse(row.LastIndexedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var indexedAt)) return false;
        // mtime has one-second resolution, so trust it only when the file was written well before indexing.
        return new DateTimeOffset(info.LastWriteTimeUtc).AddSeconds(2) <= indexedAt;
    }

    private bool IsBinary(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[4096];
            var n = fs.Read(buf, 0, buf.Length);
            for (var i = 0; i < n; i++) if (buf[i] == 0) return true;
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Every way File.OpenRead can refuse — a locked file, a denied ACL, a
            // path holding characters the platform rejects, an I/O error — means
            // the same thing here: the file is not indexed. The catch stays wide
            // on purpose. Narrowing it to IOException and UnauthorizedAccessException
            // let ArgumentException escape and abort the whole pass, taking the
            // stale sweep down with it. The exclusion filter is kept for symmetry
            // with the cancellation-aware catches, not because this call can
            // throw one: File.OpenRead is synchronous and takes no token.
            _logger.LogDebug(ex, "Could not read {Path} to detect binary content; skipping it.", path);
            return true;
        }
    }

    private static string Hash(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }
}
