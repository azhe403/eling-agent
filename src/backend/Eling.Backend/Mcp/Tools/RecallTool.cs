using System.ComponentModel;
using Eling.Backend.Bootstrap;
using Eling.Backend.Dtos;
using Eling.Backend.Judging;
using Eling.Backend.Scope;
using Eling.Backend.Updates;
using Eling.Core;
using Eling.Core.Codebase;
using Eling.Core.Memory;
using Eling.Core.Recall;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// On-demand workspace context hydration. Replaces the previous <c>session_start</c>
/// tool: agents may invoke <c>recall</c> at any point in a
/// conversation to refresh the slice of memory that is relevant to the
/// current task, including memories just written by other agents. It also
/// reports the project-scope posture so the agent knows whether onboarding
/// applies (<c>adoptable</c>) without asking repeatedly.
/// </summary>
[McpServerToolType]
public sealed class RecallTool
{
    // Claude Code writes a tool result over 50,000 characters to a file and shows
    // only its start, unless the tool declares its own limit. The index
    // grows by one line per memory, so recallLimit 20 fits up to roughly 850 memories.
    internal const double MaxResultSizeChars = 100_000;

    private readonly IRecallService _recall;
    private readonly ILogger<RecallTool>? _logger;
    private readonly string? _cwd;
    private readonly string? _userHomeDirectory;
    private readonly IProjectScopePolicyStore? _projectScopePolicyStore;
    private readonly IUpdateChecker? _updateChecker;
    private readonly UpdateSnoozeStore? _updateSnooze;
    private readonly ISemanticSummarizer? _semanticSummarizer;
    private readonly SmartSaveOptions? _smartSave;
    private readonly CodebaseIndexService? _codebaseIndex;
    private readonly CodebaseWatcherService? _codebaseWatcher;
    private readonly Func<string, CancellationToken, Task<string?>> _projectDigestReader;

public RecallTool(
        IRecallService recall,
        ILogger<RecallTool>? logger = null,
        string? cwd = null,
        string? userHomeDirectory = null,
        IProjectScopePolicyStore? policyStore = null,
        IUpdateChecker? updateChecker = null,
        ISemanticSummarizer? summarizer = null,
        SmartSaveOptions? smartSave = null,
        CodebaseIndexService? codebaseIndex = null,
        CodebaseWatcherService? watcher = null,
        Func<string, CancellationToken, Task<string?>>? projectDigestReader = null,
        UpdateSnoozeStore? updateSnooze = null)
    {
        _recall = recall;
        _updateSnooze = updateSnooze;
        _logger = logger;
        _cwd = cwd;
        _userHomeDirectory = userHomeDirectory;
        _projectScopePolicyStore = policyStore;
        _updateChecker = updateChecker;
        _semanticSummarizer = summarizer;
        _smartSave = smartSave;
        _codebaseIndex = codebaseIndex;
        _codebaseWatcher = watcher;
        _projectDigestReader = projectDigestReader ?? DefaultProjectDigestReader;
    }

    private static async Task<string?> DefaultProjectDigestReader(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        return await File.ReadAllTextAsync(path, cancellationToken);
    }

    [McpMeta("anthropic/maxResultSizeChars", MaxResultSizeChars)]
    [McpServerTool(Name = "recall"), Description("Call this BEFORE answering or acting, not after. On the first user turn of any session, on every step progression/subtask transition, and whenever the topic shifts, call this first — with a BROAD topic set: topics derived from the current step or message AND topics covering other relevant areas (standing rules and preferences, standing decisions, lessons and known gotchas, workflow and repo conventions, recently touched work); never anchor solely on the opening message's subject. Pass the topics as the top-level `topics` array (the legacy `context: { topics: [...] }` wrapper is still accepted; a non-empty top-level `topics` replaces it). It costs ~500ms and prevents wrong assumptions about project conventions and past decisions. After a session-start call, check `stats.recallCount`: if it is 0, the call was mis-shaped or matched nothing — re-issue with a top-level `topics` array and broader terms before proceeding (bounded retries). Also triggers on 'eling <topic>'. When topic recall returns more than `recallLimit` items, the response also carries `recallSummary` — an index of every overflowing item (the ones the limit would drop), grouped per memory type in `typeGroups` with one `<id> <excerpt>` line each; read the full text of a relevant line with `memory_get` (scope 'merged'). `paragraphs` is added when a semantic judge summarized them. Pass `summarizeOverflow: false` to skip it. Every response also carries `standingMemories` — a topic-independent baseline of standing rules/preferences, standing decisions, and lessons (project-first, capped); read it on session start even when your topic call was narrow, because it is the server-enforced consistency spine. A memory appears once: one already in `recallMemories` is not repeated in `standingMemories`, and neither is repeated in `recentMemories`. Returns topic-relevant full memories (search-based recall), the most recently updated active memories (so writes from other agents are visible), the standing baseline, the overflow digest, outstanding intentions with their trigger-match state, the project-scope posture (posture, policy, adoptable) so the agent can offer onboarding only when adoptable, codebase status (file/chunk counts, freshness, watcher state), and lightweight stats. When a readable per-project digest exists in the canonical project-local shard, the response carries it as `projectDigest` (path + full Markdown content) — read it at session start as the human-readable state of the project.")]
    public async Task<RecallResponse> RecallAsync(
        [Description("Legacy wrapper kept for older clients: { topics, filePath, project }. Prefer the top-level `topics` and `filePath`; `project` is ignored.")] RecallContextInput? context = null,
        [Description("Max recalled memories (default -1, -1 = unlimited and no recallSummary). Suggested: 20 — the top 20 arrive in full and every further relevant hit is listed as one line in recallSummary.")] int recallLimit = -1,
        [Description("Max recent memories (default 10).")] int recentLimit = 10,
        [Description("project | global | merged (default merged).")] string scope = "merged",
        [Description("Topics to search for: the primary way to pass them. When non-empty, replaces context.topics.")] string[]? topics = null,
        [Description("List the recall items beyond recallLimit in recallSummary (default true). Set false to skip for minimum latency.")] bool summarizeOverflow = true,
        [Description("File the agent is working on; matched against file-pattern intentions. Optional.")] string? filePath = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var ctx = context is null
                ? null
                : new RecallContext(context.Topics ?? [], context.FilePath, context.Project);

            if (!string.IsNullOrWhiteSpace(filePath))
            {
                ctx = new RecallContext(ctx?.Topics ?? [], filePath, ctx?.ProjectRoot);
            }

            // Convenience alias: agents intuitively pass a top-level topics
            // array; older builds silently ignored that shape. When present
            // and non-empty, the alias replaces context.topics.
            if (topics is not null)
            {
                var alias = topics.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
                if (alias.Length > 0)
                {
                    ctx = new RecallContext(alias, ctx?.FilePath, ctx?.ProjectRoot);
                    _logger?.LogInformation(
                        "recall normalized a top-level topics alias ({TopicCount} topic(s)) into context",
                        alias.Length);
                }
            }

            var result = await _recall.RecallAsync(ctx, recallLimit, recentLimit, scope, cancellationToken);
            _logger?.LogInformation(
                "recall returned {RecallCount} recalled, {StandingCount} standing, {OverflowCount} overflow, {RecentCount} recent, {SkillCount} skill(s), {IntentionCount} intention(s) (scope={Scope})",
                result.RecallMemories.Count, result.StandingMemories?.Count ?? 0, result.OverflowMemories?.Count ?? 0, result.RecentMemories.Count, result.Skills?.Count ?? 0, result.Intentions.Count, scope);

            var posture = await ProjectScopePosture.EvaluateAsync(_cwd, _userHomeDirectory, _projectScopePolicyStore);

            // Each memory is sent once, in the first list that has it.
            var sent = result.RecallMemories.Select(hit => hit.Memory.Id).ToHashSet();
            var standing = (result.StandingMemories ?? []).Where(hit => sent.Add(hit.Memory.Id)).ToList();
            var recent = result.RecentMemories.Where(memory => sent.Add(memory.Memory.Id)).ToList();

            var dashboardUrl = $"http://127.0.0.1:{DashboardPort.Resolve()}";
            var response = new RecallResponse
            {
                RecallMemories = result.RecallMemories.Select(RecallMemory.From).ToList().AsReadOnly(),
                RecentMemories = recent.Select(RecallMemory.From).ToList().AsReadOnly(),
                StandingMemories = standing.Select(RecallMemory.From).ToList().AsReadOnly(),
                Skills = result.Skills?.Select(SkillReferenceDto.From).ToList().AsReadOnly() ?? [],
                Intentions = result.Intentions.Select(RecallIntention.From).ToList().AsReadOnly(),
                Stats = RecallStatsDto.From(result.Stats),
                RecallAt = DateTimeOffset.Now,
                DashboardUrl = dashboardUrl,
                DashboardHint = $"Eling has a web dashboard at {dashboardUrl} - memories, logs, approvals, settings.",
                ProjectScope = new RecallProjectScopeDto
                {
                    Posture = posture.Posture,
                    Policy = posture.Policy,
                    Adoptable = posture.Adoptable,
                    Initialized = posture.Initialized,
                    HeadRoot = posture.HeadRoot
                }
            };

            response.Stats.RecentCount = recent.Count;
            response.RecallSummary = recallLimit == -1
                ? null
                : await BuildRecallSummaryAsync(result.OverflowMemories, summarizeOverflow, cancellationToken);

            await AttachProjectDigestAsync(response, cancellationToken);
            await AttachCodebaseStatusAsync(response, cancellationToken);
            await AttachAboutAsync(response, cancellationToken);
            return response;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "recall threw an exception (scope={Scope}, recallLimit={RecallLimit}, recentLimit={RecentLimit})", scope, recallLimit, recentLimit);
            throw;
        }
    }

    /// <summary>
    /// Indexes the overflow hits — the relevant memories beyond
    /// <c>recallLimit</c> that the limit would otherwise drop. The semantic
    /// summarizer adds digest paragraphs when available; every failure leaves
    /// the index alone and is recorded in
    /// <see cref="RecallSummaryDto.Note"/>, mirroring the save pipeline's
    /// judge-failed posture so a dead provider is diagnosable, not silent.
    /// </summary>
    private async Task<RecallSummaryDto?> BuildRecallSummaryAsync(
        IReadOnlyList<RecallHit>? overflow,
        bool summarizeOverflow,
        CancellationToken cancellationToken)
    {
        if (!summarizeOverflow || overflow is null || overflow.Count == 0)
        {
            return null;
        }

        var items = overflow.Select(h => h.Memory).ToList();
        var summary = new RecallSummaryDto
        {
            ItemCount = overflow.Count,
            SummarizedCount = items.Count,
            Source = "heuristic",
            TypeGroups = RecallSummaryIndex.Build(items)
        };

        if (_semanticSummarizer is null)
        {
            summary.Note = "judge not configured; index only";
            return summary;
        }

        var budget = (_smartSave ?? new SmartSaveOptions()).JudgeTimeout;
        try
        {
            using var timeout = new CancellationTokenSource(budget);
            var digest = await _semanticSummarizer.SummarizeAsync(items, timeout.Token);
            if (digest.Paragraphs.Count > 0)
            {
                summary.Source = digest.Source;
                summary.Paragraphs = digest.Paragraphs;
            }
            else
            {
                summary.Note = "judge returned no usable summary; index only";
            }
        }
        catch (OperationCanceledException)
        {
            summary.Note = $"judge timed out after {budget.TotalSeconds:0}s; index only";
        }
        catch (Exception ex)
        {
            // Transport, provider, and parsing faults land here. Record only the
            // exception type: provider errors can carry header or key material.
            summary.Note = $"judge-failed: {ex.GetType().Name}; index only";
        }

        return summary;
    }

    /// <summary>
    /// Attaches the readable per-project digest from the canonical project-local
    /// shard. Digest failures are advisory: a missing or unreadable file simply
    /// omits the section rather than breaking recall.
    /// </summary>
    private async Task AttachProjectDigestAsync(RecallResponse response, CancellationToken cancellationToken)
    {
        try
        {
            var start = _cwd ?? Directory.GetCurrentDirectory();
            var canonicalRoot = CanonicalProjectRoot.Resolve(start);
            var path = Path.Combine(ElingPaths.ResolveProjectLocalDir(canonicalRoot), "memory-digest.md");
            var content = await _projectDigestReader(path, cancellationToken);
            if (!string.IsNullOrWhiteSpace(content))
            {
                response.ProjectDigest = new ProjectDigestDto(path, content!);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to attach the project digest to recall");
        }
    }

    /// <summary>
    /// Attaches the codebase status for the current workspace. Isolated in its own
    /// try block so an indexer query failure can never break recall itself.
    /// </summary>
    private async Task AttachCodebaseStatusAsync(RecallResponse response, CancellationToken cancellationToken)
    {
        if (_codebaseIndex is null)
        {
            return;
        }

        try
        {
            var stats = await _codebaseIndex.GetStatsAsync(cancellationToken);
            response.Codebase = new CodebaseStatusResponse(
                _codebaseIndex.ProjectRoot,
                stats.LastIndexedAt,
                stats.FileCount,
                stats.ChunkCount,
                WatcherActive: _codebaseWatcher?.IsActive ?? false,
                PendingFiles: 0,
                stats.DbPath);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to attach codebase status to recall");
        }
    }

    /// <summary>
    /// Attaches the about block, which is always present. Isolated in its own
    /// try block so a checker failure can never break recall itself.
    /// </summary>
    private async Task AttachAboutAsync(RecallResponse response, CancellationToken cancellationToken)
    {
        response.About = AboutDto.Unavailable(UpdateChecker.ResolveCurrentVersion());
        if (_updateChecker is null)
        {
            return;
        }

        try
        {
            response.About = AboutDto.FromStatus(await _updateChecker.GetStatusAsync(cancellationToken));
            if (_updateSnooze?.IsSnoozedToday() == true)
            {
                // "Later" silences only the offer; the version facts stay visible.
                response.About.OfferHint = null;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to attach the update notice to recall");
        }
    }
}
