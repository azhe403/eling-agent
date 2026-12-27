using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Dtos;
using Eling.Core.Audit;
using Eling.Core.Codebase;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// Search the codebase index (FTS Porter+trigram, BM25 ranking).
/// Returns path + line range + snippet ready to inject. Scope "all" (the
/// default) federates over every indexed workspace, closed ones included
/// (read-only, missing indexes skipped), and each hit carries its root so the
/// caller can tell projects apart; "project" reads this workspace only.
/// Files mode (`match='path'|'file'`) matches the query against the indexed
/// file paths and answers with file rows (path, chunk count, last indexed)
/// instead of content hits — no line ranges, no snippet.
/// Never throws on a missing index — returns empty hits with a hint to run
/// codebase_index.
/// Each completed search records one <c>codebase_search</c> access entry with
/// the query text and the hit count; file contents never enter the trail
/// (design §3: metadata only).
/// </summary>
[McpServerToolType]
public sealed class CodebaseSearchTool
{
    private readonly CodebaseIndexService _codebaseIndex;
    private readonly RuntimeRegistry? _runtimeRegistry;
    private readonly CodebaseAuditRecorder _codebaseAuditRecorder;
    private readonly ILogger<CodebaseSearchTool>? _logger;

    public CodebaseSearchTool(
        CodebaseIndexService svc,
        RuntimeRegistry? registry = null,
        ILogger<CodebaseSearchTool>? logger = null,
        IAuditLogger? audit = null)
    {
        _codebaseIndex = svc;
        _runtimeRegistry = registry;
        _codebaseAuditRecorder = CodebaseAuditRecorder.Create(audit);
        _logger = logger;
    }

    [McpServerTool(Name = "codebase_search"), Description("FIRST move for locating code — call this before any host-native grep/glob/shell search, which cost more tokens and more round-trips for the same answer. Ranks the FTS index (Porter+trigram, BM25) and returns, per hit, path + line range + snippet ready to inject, so one call usually replaces grep -> list files -> read several files -> grep again. Searches GLOBALLY by default: every indexed workspace, closed ones included, so a hit from another project tells you which root it came from. Narrow the search instead of widening the term: pathPrefix for a folder prefix, matchPath for a path substring ('utils' anywhere in the path), filePattern for a file type, projectFilter for a workspace by folder name, scope 'project' for this workspace only, and projects for exact roots. match 'file' or 'path' to find files by name/path instead of contents (returns file rows, no line ranges; pathPrefix/matchPath/filePattern apply to content only). Query the concept ('tool registration', 'server instructions'), not only the exact identifier; then read just the returned line ranges. Returns empty hits with a hint when no index exists — that is the only reason to fall back to native search.")]
    public async Task<CodebaseSearchResponse> SearchAsync(
        [Description("Search query: words or a short concept from the code, e.g. 'tool registration' or 'AddElingMcpTools'. FTS matches stems, so 'recall' also finds 'recalling'. Prefer concept terms over long verbatim strings.")] string query,
        [Description("Max hits (1-50, default 10).")] int limit = 10,
        [Description("Filter by path prefix, e.g. src/backend — use this to narrow instead of adding more query terms.")] string? pathPrefix = null,
        [Description("Glob-ish file filter, e.g. *.cs or *.md.")] string? filePattern = null,
        [Description("Narrow the search by workspace folder name, e.g. 'eling-agent'. Case-insensitive substring of the root's last segment; use it to keep a global search to one or two workspaces without knowing their absolute paths.")] string? projectFilter = null,
        [Description("Scope: 'all' (default, every indexed workspace) or 'project' (this workspace only, do this to keep a search local).")] string scope = "all",
        [Description("Explicit workspace roots to search, e.g. [\"C:/Proj/A\"]. Overrides scope when non-empty.")] string[]? projects = null,
        [Description("What the query is matched against: 'content' (default, FTS over file contents), 'path' (workspace-relative path, folders included), 'file' (file name only). 'path'/'file' return file rows, not line ranges; pathPrefix/filePattern apply to content only.")] string? match = null,
        [Description("Narrow content-mode results to files whose workspace-relative path contains this text (case-insensitive substring, e.g. 'utils' or 'src/backend'). Content search only; ignored when match is 'path' or 'file'.")] string? matchPath = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var clamped = Math.Min(Math.Max(limit, 1), 50);
        if (string.IsNullOrWhiteSpace(query))
        {
            sw.Stop();
            return new CodebaseSearchResponse([], new CodebaseSearchStats(0, sw.ElapsedMilliseconds, false, "Query is empty."));
        }
        // What the query is matched against. Absent or blank means content —
        // the original FTS behaviour — and anything outside the three values
        // is reported, not guessed at.
        var parsed = (match ?? "content").Trim().ToLowerInvariant();
        if (parsed is not ("content" or "path" or "file"))
        {
            sw.Stop();
            _logger?.LogWarning("Rejected codebase search match: {Match}", match);
            await _codebaseAuditRecorder.RecordSearchAsync(query, 0, _codebaseIndex.ProjectRoot, (int)sw.ElapsedMilliseconds, AuditOutcome.Error);
            return new CodebaseSearchResponse([], new CodebaseSearchStats(0, sw.ElapsedMilliseconds, false, $"Invalid match '{match}'. Valid: content, path, file."));
        }
        // The content-mode path filter: a substring that can sit anywhere in
        // the workspace-relative path, unlike pathPrefix's anchored-at-the-start
        // match. Files mode has its own path matching and ignores it.
        var contains = string.IsNullOrWhiteSpace(matchPath) ? null : matchPath.Trim();
        var filesMode = parsed != "content";

        try
        {
            var prefix = string.IsNullOrWhiteSpace(pathPrefix) ? null : pathPrefix;
            // Model-supplied roots get the same validation as the REST
            // endpoints: a tool argument must not be a way around the
            // exclusion gate the registry enforces.
            var explicitRoots = ElingPaths.EnsureCodebaseRootsAllowed(projects ?? []).ToList();
            IReadOnlyList<string>? searchedRoots;
            if (explicitRoots.Count > 0)
            {
                searchedRoots = explicitRoots;
            }
            else if (string.Equals(scope, "project", StringComparison.OrdinalIgnoreCase))
            {
                // The narrow case: this workspace's own index, not federated.
                searchedRoots = null;
            }
            else
            {
                // Global by default: every indexed workspace, not only the
                // ones a live runtime happens to cover. A codebase index is a
                // read-only file in the global store, so a closed workspace's
                // index is still fully readable - the same reasoning
                // AliveOrRegisteredAsync documents. Searching only Alive()
                // would make a "global" default silently miss closed projects.
                var roots = await SearchableRootsAsync(cancellationToken);
                roots = ApplyProjectFilter(roots, projectFilter);
                if (roots.Count == 0)
                {
                    // The filter excluded everything - report that plainly in
                    // the shape the caller asked for, rather than answering a
                    // files-mode request with content mode's shape.
                    sw.Stop();
                    var reason = $"No indexed workspace matches projectFilter '{projectFilter}'.";
                    await _codebaseAuditRecorder.RecordSearchAsync(query, 0, _codebaseIndex.ProjectRoot, (int)sw.ElapsedMilliseconds);
                    return filesMode
                        ? new CodebaseSearchResponse([], new CodebaseSearchStats(0, sw.ElapsedMilliseconds, false, reason), "files", [])
                        : new CodebaseSearchResponse([], new CodebaseSearchStats(0, sw.ElapsedMilliseconds, false, reason));
                }
                searchedRoots = roots;
            }
            if (filesMode)
                return await FilesResponseAsync(query, clamped, KindFor(parsed), searchedRoots, sw, cancellationToken);
            IReadOnlyList<ScopedCodebaseHit> hits;
            IReadOnlyDictionary<string, int>? federatedTotals = null;
            if (searchedRoots is null)
            {
                hits = (await _codebaseIndex.SearchAsync(query, clamped, prefix, filePattern, contains, cancellationToken))
                    .Select(h => new ScopedCodebaseHit(_codebaseIndex.ProjectRoot, h.Path, h.StartLine, h.EndLine, h.Content, h.Score, h.TotalMatches))
                    .ToList();
            }
            else
            {
                var federated = await _codebaseIndex.SearchAllWithTotalsAsync(query, clamped, searchedRoots, prefix, filePattern, contains, cancellationToken);
                hits = federated.Hits;
                federatedTotals = federated.TotalByRoot;
            }
            // filePattern rides down into SQL, so the limit is already taken
            // from the filtered set - trimming here again would only hide rows.
            var filtered = hits.ToList();
            sw.Stop();
            // An empty hit list means "no match" only when an index actually
            // exists to match against. Reporting fresh=true with no index on
            // disk would have the caller conclude the code is absent, so
            // derive it from the DB's presence.
            var fresh = HasIndexOnDisk(searchedRoots, _codebaseIndex.ProjectRoot);
            var hint = filtered.Count == 0
                ? fresh
                    ? "No hits matched the query and filters."
                    : "No index for this scope. Run codebase_index to build it."
                : null;
            await _codebaseAuditRecorder.RecordSearchAsync(query, filtered.Count, _codebaseIndex.ProjectRoot, (int)sw.ElapsedMilliseconds);
            // The total is the complete match count, not the page size: the
            // federated passes carry their own per-root totals; the local
            // pass stamps each hit with its complete match count.
            var totalHits = federatedTotals is not null
                ? federatedTotals.Values.Sum()
                : hits.Count > 0 ? hits.Max(h => h.TotalMatches) : 0;
            return new CodebaseSearchResponse(
                filtered.Select(h => new CodebaseSearchHit(h.ProjectRoot, h.Path, h.StartLine, h.EndLine, h.Content, h.Score)).ToList(),
                new CodebaseSearchStats(totalHits, sw.ElapsedMilliseconds, fresh, hint));
        }
        catch (ArgumentException ex)
        {
            // Scope validation rejected a root. A tool has no status code to
            // return, so hand the reason back in the response — the caller can
            // correct its own arguments instead of retrying blindly.
            sw.Stop();
            _logger?.LogWarning("Rejected codebase search scope: {Reason}", ex.Message);
            await _codebaseAuditRecorder.RecordSearchAsync(query, 0, _codebaseIndex.ProjectRoot, (int)sw.ElapsedMilliseconds, AuditOutcome.Error);
            return new CodebaseSearchResponse([], new CodebaseSearchStats(0, sw.ElapsedMilliseconds, false, ex.Message));
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger?.LogError(ex, "Codebase search failed for query {Query} (scope={Scope}).", query, scope);
            await _codebaseAuditRecorder.RecordSearchAsync(query, 0, _codebaseIndex.ProjectRoot, (int)sw.ElapsedMilliseconds, AuditOutcome.Error);
            return new CodebaseSearchResponse([], new CodebaseSearchStats(0, sw.ElapsedMilliseconds, false, "Search failed or index missing. Run codebase_index first."));
        }
    }

    /// <summary>
    /// Every workspace root the global default should read: the live ones plus
    /// the registered-but-closed ones, de-duplicated and always including this
    /// project first so ties favor local code.
    /// </summary>
    private async Task<IReadOnlyList<string>> SearchableRootsAsync(CancellationToken ct)
    {
        if (_runtimeRegistry is null)
            return [_codebaseIndex.ProjectRoot];

        // AliveOrRegisteredAsync already drops the excluded/never-indexed roots
        // and gives live processes precedence over remembered rows.
        var all = await _runtimeRegistry.AliveOrRegisteredAsync(ct).ConfigureAwait(false);
        var roots = all
            .Where(r => r.CodebaseEnabled && File.Exists(ElingPaths.ResolveCodebaseDbPath(r.CodebaseRoot())))
            .Select(r => r.CodebaseRoot())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!roots.Any(r => string.Equals(Path.GetFullPath(r), _codebaseIndex.ProjectRoot, StringComparison.OrdinalIgnoreCase)))
            roots.Insert(0, _codebaseIndex.ProjectRoot);
        return roots;
    }

    /// <summary>
    /// Narrows a global search to workspaces whose folder name contains
    /// <paramref name="filter"/> (case-insensitive). A null/blank filter keeps
    /// every root, and the current project always survives so a filter typo
    /// never hides the workspace the caller is standing in.
    /// </summary>
    private IReadOnlyList<string> ApplyProjectFilter(IReadOnlyList<string> roots, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return roots;

        var needle = filter.Trim();
        var kept = roots
            .Where(r => string.Equals(Path.GetFullPath(r), _codebaseIndex.ProjectRoot, StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(Path.TrimEndingDirectorySeparator(r))
                            .Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Only the current project survived: the filter matched nothing else,
        // which is worth saying out loud instead of searching anyway.
        return kept.Count == 1
               && string.Equals(Path.GetFullPath(kept[0]), _codebaseIndex.ProjectRoot, StringComparison.OrdinalIgnoreCase)
               && !Path.GetFileName(Path.TrimEndingDirectorySeparator(_codebaseIndex.ProjectRoot))
                   .Contains(needle, StringComparison.OrdinalIgnoreCase)
            ? []
            : kept;
    }

    /// <summary>
    /// The files-mode answer: run the file search instead of the FTS and
    /// return file rows. The per-root totals come from the untrimmed match
    /// set, so Stats.TotalHits does not move with the limit — the same
    /// semantics the dashboard's totalHits has. Hits stays empty: a file
    /// row is not a location in a file.
    /// </summary>
    private async Task<CodebaseSearchResponse> FilesResponseAsync(
        string query,
        int limit,
        CodebaseFileMatch match,
        IReadOnlyList<string>? roots,
        Stopwatch sw,
        CancellationToken cancellationToken)
    {
        var fileSearch = await _codebaseIndex.SearchFilesWithTotalsAsync(query, limit, match, roots, cancellationToken);
        var files = fileSearch.Files;
        sw.Stop();
        // An empty file list means "no match" only when an index actually
        // exists to match against — same rule the content branch applies.
        var fresh = HasIndexOnDisk(roots, _codebaseIndex.ProjectRoot);
        var hint = files.Count == 0
            ? fresh
                ? "No files matched the query and filters."
                : "No index for this scope. Run codebase_index to build it."
            : null;
        await _codebaseAuditRecorder.RecordSearchAsync(query, files.Count, _codebaseIndex.ProjectRoot, (int)sw.ElapsedMilliseconds);
        var rows = files
            .Select(f => new CodebaseSearchFile(f.ProjectRoot, f.Path, f.ChunkCount, f.LastIndexedAt))
            .ToList();
        return new CodebaseSearchResponse(
            [],
            new CodebaseSearchStats(fileSearch.TotalByRoot.Values.Sum(), sw.ElapsedMilliseconds, fresh, hint),
            "files",
            rows);
    }

    /// <summary>
    /// The file-match kind for the non-content scopes: the whole
    /// workspace-relative path when 'path', the file name only otherwise.
    /// </summary>
    private static CodebaseFileMatch KindFor(string parsed)
        => parsed == "path" ? CodebaseFileMatch.Path : CodebaseFileMatch.FileName;

    /// <summary>
    /// True when at least one index in the searched scope exists on disk. Null
    /// roots mean this project's own index.
    /// </summary>
    private static bool HasIndexOnDisk(IReadOnlyList<string>? roots, string localRoot)
    {
        if (roots is null) return File.Exists(ElingPaths.ResolveCodebaseDbPath(localRoot));
        return roots.Any(r => File.Exists(ElingPaths.ResolveCodebaseDbPath(r)));
    }
}
