using Eling.Core.Exceptions;
using Eling.Core.Memory.Storage;

namespace Eling.Core.Memory;

public class MemoryMaintenanceService : IMemoryMaintenanceService
{
    private readonly IScopedMemoryService _scoped;

    public MemoryMaintenanceService(IScopedMemoryService scoped)
    {
        ArgumentNullException.ThrowIfNull(scoped);
        _scoped = scoped;
    }

    public async Task<MaintenanceReport> RunAsync(MaintenanceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SimilarityThreshold < 0 || request.SimilarityThreshold > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "similarityThreshold must be in [0, 1].");
        }
        if (request.StaleDays < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "staleDays must be >= 0.");
        }

        // Merged scans every tier; each scope gets its OWN storage list, so a
        // finding's scope label is always truthful. An unwired local shard or
        // an uninitialized project scope contributes an empty scan, never a
        // crash and never another scope's list.
        var scopes = request.Scope == MaintenanceScope.Merged
            ? new[] { MaintenanceScope.ProjectLocal, MaintenanceScope.Project, MaintenanceScope.Global }
            : new[] { request.Scope };

        var allFindings = new List<MaintenanceFinding>();
        var stats = new MaintenanceStats();
        var notes = new List<string>();

        foreach (var scope in scopes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var service = ResolveService(scope);
            if (service is null)
            {
                continue;
            }

            var scoped = await service.ListAllAsync();
            stats.MemoriesScanned += scoped.Count;
            var scopeFindings = await RunForScopeAsync(scope, scoped, request, stats, notes, cancellationToken);
            allFindings.AddRange(scopeFindings);
        }

        // An explicitly requested archive id that no scanned scope owns is a
        // caller mistake worth reporting, not a silent no-op.
        if (request.Operations.Contains(MaintenanceOperation.Archive) && request.ArchiveMemoryIds.Count > 0)
        {
            var found = allFindings
                .Where(f => f.Operation == MaintenanceOperation.Archive)
                .SelectMany(f => f.MemoryIds)
                .ToHashSet(StringComparer.Ordinal);
            stats.Skipped += request.ArchiveMemoryIds.Count(id => !found.Contains(id));
        }

        // An explicitly requested export-skill id that no scanned scope owns
        // is a caller mistake worth reporting.
        if (request.Operations.Contains(MaintenanceOperation.ExportSkill) && request.ExportSkillMemoryIds.Count > 0)
        {
            var found = allFindings
                .Where(f => f.Operation == MaintenanceOperation.ExportSkill)
                .SelectMany(f => f.MemoryIds)
                .ToHashSet(StringComparer.Ordinal);
            stats.Skipped += request.ExportSkillMemoryIds.Count(id => !found.Contains(id));
        }

        // Consolidate needs >= 2 ids in one scope plus non-blank content; any
        // request that produced no finding is a caller mistake, reported once.
        if (request.Operations.Contains(MaintenanceOperation.Consolidate) && request.ConsolidateMemoryIds.Count > 0
            && !allFindings.Any(f => f.Operation == MaintenanceOperation.Consolidate))
        {
            stats.Skipped++;
        }

        if (!request.DryRun)
        {
            await ApplyApprovedAsync(allFindings, request, stats, cancellationToken);
        }

        return new MaintenanceReport
        {
            DryRun = request.DryRun,
            Findings = allFindings,
            Stats = stats,
            Notes = notes.Count == 0 ? null : notes
        };
    }

    private async Task<List<MaintenanceFinding>> RunForScopeAsync(
        MaintenanceScope scope,
        IReadOnlyCollection<Memory> memories,
        MaintenanceRequest request,
        MaintenanceStats stats,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        var findings = new List<MaintenanceFinding>();
        var dedupedMemoryIds = new HashSet<MemoryId>();

        if (request.Operations.Contains(MaintenanceOperation.Dedup))
        {
            var dedupFindings = DetectExactDuplicates(scope, memories);
            foreach (var finding in dedupFindings)
            {
                foreach (var idValue in finding.MemoryIds)
                {
                    dedupedMemoryIds.Add(MemoryId.Parse(idValue));
                }
            }
            stats.DuplicateGroups += dedupFindings.Count;
            findings.AddRange(dedupFindings);
        }

        if (request.Operations.Contains(MaintenanceOperation.Merge))
        {
            var mergeCandidates = memories
                .Where(m => m.Status == MemoryStatus.Active && !dedupedMemoryIds.Contains(m.Id))
                .ToList();
            var mergeFindings = DetectFuzzyMergeGroups(scope, mergeCandidates, request.SimilarityThreshold);
            stats.MergeGroups += mergeFindings.Count;
            findings.AddRange(mergeFindings);
        }

        if (request.Operations.Contains(MaintenanceOperation.Cleanup))
        {
            var cleanupFindings = DetectCleanupCandidates(scope, memories, request.StaleDays);
            stats.CleanupCandidates += cleanupFindings.Count;
            findings.AddRange(cleanupFindings);
        }

        if (request.Operations.Contains(MaintenanceOperation.Reconcile))
        {
            var reconcileFindings = DetectReconcileCandidates(scope);
            stats.OrphanFiles += reconcileFindings.Count(f => f.ProposedAction == MaintenanceProposedAction.Index);
            stats.DanglingEntries += reconcileFindings.Count(f => f.ProposedAction == MaintenanceProposedAction.RemoveFromIndex);
            findings.AddRange(reconcileFindings);
            // No IMemoryStoreResolver is registered, so drift cannot be read at
            // all. Say so instead of letting zero findings look like zero drift.
            notes.Add($"reconcile skipped: no store resolver for scope {ScopeName(scope)}");
        }

        if (request.Operations.Contains(MaintenanceOperation.Archive))
        {
            var archiveFindings = DetectArchiveCandidates(scope, memories, request.ArchiveMemoryIds);
            stats.ArchiveCandidates += archiveFindings.Count;
            findings.AddRange(archiveFindings);
        }

        if (request.Operations.Contains(MaintenanceOperation.ExportSkill))
        {
            var exportFindings = DetectExportSkillCandidates(scope, memories, request.ExportSkillMemoryIds);
            findings.AddRange(exportFindings);
        }

        if (request.Operations.Contains(MaintenanceOperation.Consolidate))
        {
            findings.AddRange(DetectConsolidateCandidates(scope, memories, request));
        }

        return findings;
    }

    /// <summary>
    /// One finding per scope that holds at least two of the requested ids and
    /// a non-blank agent-authored content. The server never invents merged
    /// prose, so without content (or with a single id) there is nothing to do
    /// and the aggregate pass counts the request as skipped.
    /// </summary>
    private static List<MaintenanceFinding> DetectConsolidateCandidates(
        MaintenanceScope scope,
        IReadOnlyCollection<Memory> memories,
        MaintenanceRequest request)
    {
        var findings = new List<MaintenanceFinding>();
        if (request.ConsolidateMemoryIds.Count == 0 || string.IsNullOrWhiteSpace(request.ConsolidateContent))
        {
            return findings;
        }

        var ids = memories
            .Where(m => request.ConsolidateMemoryIds.Contains(m.Id.Value))
            .Select(m => m.Id.Value)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToList();
        if (ids.Count < 2)
        {
            return findings;
        }

        findings.Add(new MaintenanceFinding
        {
            Key = $"consolidate:{scope.ToString().ToLowerInvariant()}:{string.Join(",", ids)}",
            Operation = MaintenanceOperation.Consolidate,
            Scope = scope,
            MemoryIds = ids,
            ProposedAction = MaintenanceProposedAction.Merge,
            Reason = $"agent-authored merge of {ids.Count} overlapping memories"
        });
        return findings;
    }

    /// <summary>
    /// Turns an explicitly requested id into a finding only when the id exists
    /// in this scope's list. An id that lives in another scope produces no
    /// finding here; the caller's aggregate pass counts it as skipped once
    /// every scope has been scanned.
    /// </summary>
    private static List<MaintenanceFinding> DetectArchiveCandidates(
        MaintenanceScope scope,
        IReadOnlyCollection<Memory> memories,
        IReadOnlySet<string> requestedIds)
    {
        var findings = new List<MaintenanceFinding>();
        if (requestedIds.Count == 0)
        {
            return findings;
        }

        foreach (var memory in memories)
        {
            if (!requestedIds.Contains(memory.Id.Value))
            {
                continue;
            }

            findings.Add(new MaintenanceFinding
            {
                Key = $"archive:{scope.ToString().ToLowerInvariant()}:{memory.Id.Value}",
                Operation = MaintenanceOperation.Archive,
                Scope = scope,
                MemoryIds = [memory.Id.Value],
                ProposedAction = MaintenanceProposedAction.Archive,
                Reason = memory.Status == MemoryStatus.Active
                    ? "explicitly requested archive"
                    : $"explicitly requested archive (current status {memory.Status})"
            });
        }

        return findings;
    }

    /// <summary>
    /// Groups every requested export-skill id in this scope's list into ONE
    /// finding: the agent consolidates all the source memories into a single
    /// skill, and archiving that skill's sources is a single coordinated
    /// action, so the report shows one finding carrying every id. An id that
    /// lives in another scope produces no group here; the caller's aggregate
    /// pass counts it as skipped once every scope has been scanned.
    /// </summary>
    private static List<MaintenanceFinding> DetectExportSkillCandidates(
        MaintenanceScope scope,
        IReadOnlyCollection<Memory> memories,
        IReadOnlySet<string> requestedIds)
    {
        var findings = new List<MaintenanceFinding>();
        if (requestedIds.Count == 0)
        {
            return findings;
        }

        var ids = memories
            .Where(m => requestedIds.Contains(m.Id.Value))
            .Select(m => m.Id.Value)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0)
        {
            return findings;
        }

        findings.Add(new MaintenanceFinding
        {
            Key = $"export-skill:{scope.ToString().ToLowerInvariant()}:{string.Join(",", ids)}",
            Operation = MaintenanceOperation.ExportSkill,
            Scope = scope,
            MemoryIds = ids,
            ProposedAction = MaintenanceProposedAction.Archive,
            Reason = ids.Count == 1
                ? "export one memory to a skill and archive it"
                : $"export {ids.Count} memories to one skill and archive them"
        });

        return findings;
    }

    private IMemoryService? ResolveService(MaintenanceScope scope)
    {
        switch (scope)
        {
            case MaintenanceScope.ProjectLocal:
                return _scoped.LocalService;
            case MaintenanceScope.Global:
                return _scoped.GlobalService;
            case MaintenanceScope.Project:
                // An uninitialized project scope has nothing to scan; mirror
                // IScopedMemoryService.ListAsync("project"), which returns
                // empty instead of throwing.
                try
                {
                    return _scoped.ProjectService;
                }
                catch (ProjectScopeNotInitializedException)
                {
                    return null;
                }
            default:
                return null;
        }
    }

    private static List<MaintenanceFinding> DetectExactDuplicates(MaintenanceScope scope, IReadOnlyCollection<Memory> memories)
    {
        var findings = new List<MaintenanceFinding>();
        var groups = memories
            .Where(m => m.Status == MemoryStatus.Active)
            .GroupBy(m => (m.Type, Normalize(m.Content)))
            .Where(g => g.Count() > 1);

        foreach (var group in groups)
        {
            var ids = group.Select(m => m.Id.Value).OrderBy(v => v, StringComparer.Ordinal).ToList();
            findings.Add(new MaintenanceFinding
            {
                Key = $"dedup:{scope.ToString().ToLowerInvariant()}:{string.Join(",", ids)}",
                Operation = MaintenanceOperation.Dedup,
                Scope = scope,
                MemoryIds = ids,
                ProposedAction = MaintenanceProposedAction.Merge,
                Reason = "identical normalized content"
            });
        }

        return findings;
    }

    private static List<MaintenanceFinding> DetectFuzzyMergeGroups(
        MaintenanceScope scope,
        IReadOnlyCollection<Memory> memories,
        double threshold)
    {
        var findings = new List<MaintenanceFinding>();
        var active = memories
            .Where(m => m.Status == MemoryStatus.Active)
            .ToList();

        var parent = new Dictionary<MemoryId, MemoryId>(active.Count);
        foreach (var m in active)
        {
            parent[m.Id] = m.Id;
        }

        MemoryId Find(MemoryId id)
        {
            var current = id;
            while (parent[current] != current)
            {
                parent[current] = parent[parent[current]];
                current = parent[current];
            }
            return current;
        }

        void Union(MemoryId a, MemoryId b)
        {
            var rootA = Find(a);
            var rootB = Find(b);
            if (rootA != rootB)
            {
                parent[rootA] = rootB;
            }
        }

        for (var i = 0; i < active.Count; i++)
        {
            for (var j = i + 1; j < active.Count; j++)
            {
                var a = active[i];
                var b = active[j];
                if (a.Type != b.Type)
                {
                    continue;
                }
                var score = MemorySimilarity.CalculateJaccard(a.Content, b.Content);
                if (score >= threshold)
                {
                    Union(a.Id, b.Id);
                }
            }
        }

        var groups = active
            .GroupBy(m => Find(m.Id))
            .Where(g => g.Count() > 1)
            .OrderBy(g => g.Key.Value, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            var ids = group.Select(m => m.Id.Value).OrderBy(v => v, StringComparer.Ordinal).ToList();
            findings.Add(new MaintenanceFinding
            {
                Key = $"merge:{scope.ToString().ToLowerInvariant()}:{string.Join(",", ids)}",
                Operation = MaintenanceOperation.Merge,
                Scope = scope,
                MemoryIds = ids,
                ProposedAction = MaintenanceProposedAction.Merge,
                Reason = $"fuzzy group (jaccard >= threshold)"
            });
        }

        return findings;
    }

    private static List<MaintenanceFinding> DetectCleanupCandidates(
        MaintenanceScope scope,
        IReadOnlyCollection<Memory> memories,
        int staleDays)
    {
        var findings = new List<MaintenanceFinding>();
        var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromDays(staleDays);

        foreach (var memory in memories)
        {
            if (string.IsNullOrWhiteSpace(memory.Content))
            {
                findings.Add(new MaintenanceFinding
                {
                    Key = $"cleanup:{scope.ToString().ToLowerInvariant()}:{memory.Id.Value}:empty",
                    Operation = MaintenanceOperation.Cleanup,
                    Scope = scope,
                    MemoryIds = new[] { memory.Id.Value },
                    ProposedAction = MaintenanceProposedAction.Delete,
                    Reason = "empty content"
                });
                continue;
            }

            if (memory.Status is MemoryStatus.Archived or MemoryStatus.Superseded &&
                memory.UpdatedAt < cutoff)
            {
                findings.Add(new MaintenanceFinding
                {
                    Key = $"cleanup:{scope.ToString().ToLowerInvariant()}:{memory.Id.Value}:stale",
                    Operation = MaintenanceOperation.Cleanup,
                    Scope = scope,
                    MemoryIds = new[] { memory.Id.Value },
                    ProposedAction = MaintenanceProposedAction.Delete,
                    Reason = $"{memory.Status.ToString().ToLowerInvariant()} for >{staleDays}d"
                });
            }
        }

        return findings;
    }

    private static List<MaintenanceFinding> DetectReconcileCandidates(MaintenanceScope scope)
    {
        // Index reconcile is not implemented: there is nothing to find yet, and
        // ApplyApprovedAsync reports any stale finding as a noop instead of
        // silently pretending it ran. The caller records a report note for it.
        return new List<MaintenanceFinding>();
    }

    private static string ScopeName(MaintenanceScope scope) => scope switch
    {
        MaintenanceScope.ProjectLocal => "project-local",
        MaintenanceScope.Project => "project",
        MaintenanceScope.Global => "global",
        _ => "merged"
    };

    private static string Normalize(string content) => content.Trim().ToLowerInvariant();

    private async Task ApplyApprovedAsync(
        List<MaintenanceFinding> findings,
        MaintenanceRequest request,
        MaintenanceStats stats,
        CancellationToken cancellationToken)
    {
        foreach (var finding in findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var autoApply = finding.Operation is MaintenanceOperation.Dedup or MaintenanceOperation.Reconcile or MaintenanceOperation.Archive or MaintenanceOperation.ExportSkill or MaintenanceOperation.Consolidate;
                var approved = autoApply || request.ApproveFindingIds.Contains(finding.Key);
                if (!approved)
                {
                    finding.Result = "skipped: requires explicit approval";
                    stats.Skipped++;
                    continue;
                }

                switch (finding.ProposedAction)
                {
                    case MaintenanceProposedAction.Merge:
                        await ApplyMergeAsync(finding, request, stats, cancellationToken);
                        break;
                    case MaintenanceProposedAction.Delete:
                        await ApplyDeleteAsync(finding, stats, cancellationToken);
                        break;
                    case MaintenanceProposedAction.Archive:
                        await ApplyArchiveAsync(finding, request, stats, cancellationToken);
                        break;
                    case MaintenanceProposedAction.Index:
                    case MaintenanceProposedAction.RemoveFromIndex:
                        finding.Result = "noop: index reconcile not yet implemented";
                        stats.Skipped++;
                        continue;
                }

                finding.Applied = true;
            }
            catch (Exception ex)
            {
                finding.Result = $"failed: {ex.GetType().Name}: {ex.Message}";
                stats.Failed++;
            }
        }
    }

    private async Task ApplyMergeAsync(MaintenanceFinding finding, MaintenanceRequest request, MaintenanceStats stats, CancellationToken cancellationToken)
    {
        var service = ResolveService(finding.Scope);
        if (service is null)
        {
            finding.Result = $"skipped: scope {finding.Scope} not available";
            stats.Skipped++;
            return;
        }

        var memories = new List<Memory>();
        foreach (var idValue in finding.MemoryIds)
        {
            var memory = await service.GetByIdAsync(MemoryId.Parse(idValue));
            if (memory is null)
            {
                finding.Result = $"skipped: missing {idValue}";
                stats.Skipped++;
                return;
            }
            memories.Add(memory);
        }

        var survivor = memories.OrderBy(m => m.Id.Value, StringComparer.Ordinal).First();
        var absorbed = memories.Where(m => m.Id != survivor.Id).ToList();

        var mergedTags = memories
            .SelectMany(m => m.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        string? mostRecentSource = memories
            .Where(m => !string.IsNullOrWhiteSpace(m.Source))
            .OrderByDescending(m => m.UpdatedAt)
            .Select(m => m.Source)
            .FirstOrDefault();

        // Agent-authored merge: the survivor takes the reviewed text instead of
        // keeping the oldest content verbatim, so no detail is lost to recall.
        var survivorContent = finding.Operation == MaintenanceOperation.Consolidate
            ? request.ConsolidateContent!.Trim()
            : survivor.Content;

        // Ids may span types: a rule merged into an older fact must stay a rule, or it
        // would leave recall's standing baseline.
        MemoryType? survivorType = survivor.Type.IsStanding()
            ? null
            : memories
                .Where(m => m.Type.IsStanding())
                .OrderByDescending(m => m.UpdatedAt)
                .Select(m => (MemoryType?)m.Type)
                .FirstOrDefault();

        await service.UpdateAsync(
            survivor.Id,
            content: survivorContent,
            type: survivorType,
            tags: mergedTags.ToArray(),
            source: mostRecentSource ?? survivor.Source,
            status: MemoryStatus.Active);
        stats.Merged++;

        foreach (var a in absorbed)
        {
            await service.UpdateAsync(
                a.Id,
                content: null,
                type: null,
                tags: null,
                source: null,
                status: MemoryStatus.Superseded);
            stats.Superseded++;
        }

        finding.Result = "merged";
    }

    private async Task ApplyArchiveAsync(MaintenanceFinding finding, MaintenanceRequest request, MaintenanceStats stats, CancellationToken cancellationToken)
    {
        var service = ResolveService(finding.Scope);
        if (service is null)
        {
            finding.Result = $"skipped: scope {finding.Scope} not available";
            stats.Skipped++;
            return;
        }

        var first = await service.GetByIdAsync(MemoryId.Parse(finding.MemoryIds[0]));
        if (first is null)
        {
            finding.Result = $"skipped: missing {finding.MemoryIds[0]}";
            stats.Skipped++;
            return;
        }

        foreach (var idValue in finding.MemoryIds)
        {
            var memory = await service.GetByIdAsync(MemoryId.Parse(idValue));
            if (memory is null)
            {
                finding.Result = $"skipped: missing {idValue}";
                stats.Skipped++;
                return;
            }

            await service.UpdateAsync(
                memory.Id,
                content: null,
                type: null,
                tags: null,
                source: null,
                status: MemoryStatus.Archived);
            stats.Archived++;
        }

        if (finding.Operation == MaintenanceOperation.ExportSkill)
        {
            var sourceCount = finding.MemoryIds.Count;
            var suggestedName = request.ExportSkillName ?? DeriveSkillName(first.Content);
            var suggestedDescription = request.ExportSkillDescription
                ?? (first.Content.Length > 120 ? first.Content[..120] + "…" : first.Content);
            finding.Result = sourceCount == 1
                ? $"archived; create skill '{suggestedName}' with body from the memory content (description: {suggestedDescription}); agent may rewrite or merge with existing skills"
                : $"archived {sourceCount} memories; create one skill '{suggestedName}' by consolidating their content (description: {suggestedDescription}); agent may rewrite or merge with existing skills";
            stats.ExportedToSkill++;
        }
    }

    private static string DeriveSkillName(string content)
    {
        var words = content.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join('-', words.Take(5).Select(w => char.ToLowerInvariant(w[0]) + w[1..].ToLowerInvariant()));
        return name.Length > 50 ? name[..50] : name;
    }

    private async Task ApplyDeleteAsync(MaintenanceFinding finding, MaintenanceStats stats, CancellationToken cancellationToken)
    {
        var service = ResolveService(finding.Scope);
        if (service is null)
        {
            finding.Result = $"skipped: scope {finding.Scope} not available";
            stats.Skipped++;
            return;
        }

        foreach (var idValue in finding.MemoryIds)
        {
            await service.DeleteAsync(MemoryId.Parse(idValue));
            stats.Deleted++;
        }

        finding.Result = "deleted";
    }
}
