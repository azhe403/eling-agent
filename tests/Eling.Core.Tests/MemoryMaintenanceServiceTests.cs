using Eling.Core;
using Eling.Core.Memory;
using Eling.Core.Skill;
using Eling.Core.Skill.Storage;
using Eling.Core.Skill.Serialization;
using Xunit;

namespace Eling.Core.Tests;

public class MemoryMaintenanceServiceTests
{
    [Fact]
    public void MaintenanceRequest_DefaultOperations_ExcludeReconcile()
    {
        // Reconcile has no store resolver, so it cannot report drift. Keeping it
        // in the defaults would advertise an operation that is structurally empty.
        var request = new MaintenanceRequest();

        Assert.Equal(
            new HashSet<MaintenanceOperation>
            {
                MaintenanceOperation.Dedup,
                MaintenanceOperation.Merge,
                MaintenanceOperation.Cleanup
            },
            request.Operations);
        Assert.DoesNotContain(MaintenanceOperation.Reconcile, request.Operations);
    }

    [Fact]
    public async Task RunAsync_ReconcileWithoutStoreResolver_AddsReportNote()
    {
        var (maintenance, _, _, _, _) = NewScopedMaintenance();

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Global,
            DryRun = true,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Reconcile }
        });

        Assert.NotNull(report.Notes);
        Assert.Contains("reconcile skipped: no store resolver for scope global", report.Notes);
        Assert.DoesNotContain(report.Findings, f => f.Operation == MaintenanceOperation.Reconcile);
    }

    [Fact]
    public async Task RunAsync_WithoutReconcile_AddsNoNotes()
    {
        var (maintenance, _, _, _, _) = NewScopedMaintenance();

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Global,
            DryRun = true,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Dedup }
        });

        Assert.True(report.Notes is null || report.Notes.Count == 0);
    }

    [Fact]
    public async Task RunAsync_DryRun_DetectsFuzzyDuplicatesWithoutMutating()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Always check git status before commit", new[] { "git" }));
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Always check git status and diff before commit", new[] { "git" }));

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            SimilarityThreshold = 0.5
        });

        Assert.True(report.DryRun);
        Assert.Contains(report.Findings, f => f.Operation == MaintenanceOperation.Merge);
    }

    [Fact]
    public async Task RunAsync_ApplyMerge_MarksAbsorbedSuperseded()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var first = new Memory.Memory(MemoryType.Preference, "Always check git status before commit", new[] { "git" });
        var second = new Memory.Memory(MemoryType.Preference, "Always check git status and diff before commit", new[] { "git" });
        await storage.SaveAsync(first);
        await storage.SaveAsync(second);

        // Phase 1: dry-run to discover the merge finding key
        var dryRun = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            SimilarityThreshold = 0.5
        });
        var mergeFinding = Assert.Single(dryRun.Findings, f => f.Operation == MaintenanceOperation.Merge);
        Assert.False(mergeFinding.Applied);

        // Phase 2: apply with explicit approval
        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            SimilarityThreshold = 0.5,
            ApproveFindingIds = new HashSet<string> { mergeFinding.Key }
        });

        var appliedFinding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Merge);
        Assert.True(appliedFinding.Applied);
        Assert.Equal("merged", appliedFinding.Result);
        Assert.Equal(1, report.Stats.Merged);
        Assert.Equal(1, report.Stats.Superseded);

        var all = await service.ListAllAsync();
        var survivorId = string.CompareOrdinal(first.Id.Value, second.Id.Value) < 0 ? first.Id : second.Id;
        var absorbedId = survivorId == first.Id ? second.Id : first.Id;
        var absorbed = all.Single(m => m.Id == absorbedId);
        var survivor = all.Single(m => m.Id == survivorId);
        Assert.Equal(MemoryStatus.Superseded, absorbed.Status);
        Assert.Equal(MemoryStatus.Active, survivor.Status);
    }

    [Fact]
    public async Task RunAsync_ApplyArchive_MarksRequestedMemoryArchived()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var target = new Memory.Memory(MemoryType.Fact, "one-off incident note from 2026-11-20", new[] { "incident" });
        var keep = new Memory.Memory(MemoryType.Fact, "standing rule that must stay", new[] { "rule" });
        await storage.SaveAsync(target);
        await storage.SaveAsync(keep);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Archive },
            ArchiveMemoryIds = new HashSet<string> { target.Id.Value }
        });

        Assert.Equal(1, report.Stats.Archived);
        var archived = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Archive);
        Assert.True(archived.Applied);
        Assert.Equal(MaintenanceProposedAction.Archive, archived.ProposedAction);

        var all = await service.ListAllAsync();
        Assert.Equal(MemoryStatus.Archived, all.Single(m => m.Id == target.Id).Status);
        Assert.Equal(MemoryStatus.Active, all.Single(m => m.Id == keep.Id).Status);
    }

    [Fact]
    public async Task RunAsync_ArchiveDryRun_ListsCandidateWithoutMutating()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var target = new Memory.Memory(MemoryType.Fact, "stale incident note", new[] { "incident" });
        await storage.SaveAsync(target);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Archive },
            ArchiveMemoryIds = new HashSet<string> { target.Id.Value }
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Archive);
        Assert.False(finding.Applied);
        Assert.Equal(0, report.Stats.Archived);
        Assert.Equal(MemoryStatus.Active, (await service.GetByIdAsync(target.Id))!.Status);
    }

    [Fact]
    public async Task RunAsync_ArchiveUnknownId_CountsSkippedAndTouchesNothing()
    {
        var (maintenance, _, storage, _, _) = NewScopedMaintenance();
        var keep = new Memory.Memory(MemoryType.Fact, "untouched memory", new[] { "rule" });
        await storage.SaveAsync(keep);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Archive },
            ArchiveMemoryIds = new HashSet<string> { "01m00000000000000000000000" }
        });

        Assert.Equal(0, report.Stats.Archived);
        Assert.Equal(1, report.Stats.Skipped);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task RunAsync_Consolidate_WritesAgentContentToSurvivorAndSupersedesRest()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var a = new Memory.Memory(MemoryType.Lesson, "run tests before commit", new[] { "git" });
        var b = new Memory.Memory(MemoryType.Lesson, "run lint before push", new[] { "ci" });
        var c = new Memory.Memory(MemoryType.Lesson, "unrelated", new[] { "other" });
        await storage.SaveAsync(a);
        await storage.SaveAsync(b);
        await storage.SaveAsync(c);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Consolidate },
            ConsolidateMemoryIds = new HashSet<string> { a.Id.Value, b.Id.Value },
            ConsolidateContent = "Run tests before commit and lint before push."
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Consolidate);
        Assert.True(finding.Applied);
        Assert.Equal(1, report.Stats.Merged);
        Assert.Equal(1, report.Stats.Superseded);

        var all = await service.ListAllAsync();
        // ULID creation order does not guarantee ordinal order, so the survivor
        // is whichever id the service's ordinal rule picked, exactly as the
        // merge test above asserts.
        var survivorId = string.CompareOrdinal(a.Id.Value, b.Id.Value) < 0 ? a.Id : b.Id;
        var absorbedId = survivorId == a.Id ? b.Id : a.Id;
        var survivor = all.Single(m => m.Id == survivorId);
        Assert.Equal(MemoryStatus.Active, survivor.Status);
        Assert.Equal("Run tests before commit and lint before push.", survivor.Content);
        Assert.Contains("git", survivor.Tags);
        Assert.Contains("ci", survivor.Tags);
        Assert.Equal(MemoryStatus.Superseded, all.Single(m => m.Id == absorbedId).Status);
        Assert.Equal(MemoryStatus.Active, all.Single(m => m.Id == c.Id).Status);
    }

    [Theory]
    [InlineData(MemoryType.Fact, MemoryType.Preference, MemoryType.Preference)]
    [InlineData(MemoryType.Preference, MemoryType.Fact, MemoryType.Preference)]
    [InlineData(MemoryType.Lesson, MemoryType.Preference, MemoryType.Lesson)]
    [InlineData(MemoryType.Fact, MemoryType.Note, MemoryType.Fact)]
    public async Task RunAsync_Consolidate_MixedTypes_KeepsARuleARule(MemoryType older, MemoryType newer, MemoryType expected)
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var ids = new[] { MemoryId.NewId(), MemoryId.NewId() }.OrderBy(id => id.Value, StringComparer.Ordinal).ToArray();
        await storage.SaveAsync(new Memory.Memory(older, "children use the lead's model", id: ids[0]));
        await storage.SaveAsync(new Memory.Memory(newer, "children use a cheap model", id: ids[1]));

        await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Consolidate },
            ConsolidateMemoryIds = ids.Select(id => id.Value).ToHashSet(),
            ConsolidateContent = "Children use a cheap model."
        });

        Assert.Equal(expected, (await service.GetByIdAsync(ids[0]))!.Type);
    }

    [Fact]
    public async Task RunAsync_Consolidate_DryRun_DoesNotMutate()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var a = new Memory.Memory(MemoryType.Lesson, "rule one", new[] { "x" });
        var b = new Memory.Memory(MemoryType.Lesson, "rule two", new[] { "x" });
        await storage.SaveAsync(a);
        await storage.SaveAsync(b);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Consolidate },
            ConsolidateMemoryIds = new HashSet<string> { a.Id.Value, b.Id.Value },
            ConsolidateContent = "rules one and two"
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Consolidate);
        Assert.False(finding.Applied);
        Assert.Equal("rule one", (await service.GetByIdAsync(a.Id))!.Content);
        Assert.Equal(MemoryStatus.Active, (await service.GetByIdAsync(b.Id))!.Status);
    }

    [Fact]
    public async Task RunAsync_Consolidate_WithoutContentOrSingleId_ProducesNoFindingAndSkips()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var a = new Memory.Memory(MemoryType.Lesson, "rule one", new[] { "x" });
        var b = new Memory.Memory(MemoryType.Lesson, "rule two", new[] { "x" });
        await storage.SaveAsync(a);
        await storage.SaveAsync(b);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.Consolidate },
            ConsolidateMemoryIds = new HashSet<string> { a.Id.Value, b.Id.Value },
            ConsolidateContent = "   "
        });

        Assert.Empty(report.Findings);
        Assert.True(report.Stats.Skipped >= 1);
        Assert.Equal("rule one", (await service.GetByIdAsync(a.Id))!.Content);
        Assert.Equal(MemoryStatus.Active, (await service.GetByIdAsync(b.Id))!.Status);
    }

    [Fact]
    public async Task RunAsync_ExportSkill_MultipleMemoryIds_BecomeOneFindingAllArchived()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var a = new Memory.Memory(MemoryType.Lesson, "Always run tests before commit", new[] { "testing" });
        var b = new Memory.Memory(MemoryType.Lesson, "Always run lint before push", new[] { "testing" });
        var c = new Memory.Memory(MemoryType.Fact, "unrelated memory that stays", new[] { "other" });
        await storage.SaveAsync(a);
        await storage.SaveAsync(b);
        await storage.SaveAsync(c);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { a.Id.Value, b.Id.Value },
            ExportSkillName = "pre-commit-checks",
            ExportSkillDescription = "Run tests and lint before commit/push"
        });

        // One skill groups both source memories; both are archived.
        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.Equal(2, finding.MemoryIds.Count);
        Assert.Contains(a.Id.Value, finding.MemoryIds);
        Assert.Contains(b.Id.Value, finding.MemoryIds);
        Assert.True(finding.Applied);
        // One skill from two source memories: exportedToSkill counts skills, archived counts memories.
        Assert.Equal(1, report.Stats.ExportedToSkill);
        Assert.Equal(2, report.Stats.Archived);

        var all = await service.ListAllAsync();
        Assert.Equal(MemoryStatus.Archived, all.Single(m => m.Id == a.Id).Status);
        Assert.Equal(MemoryStatus.Archived, all.Single(m => m.Id == b.Id).Status);
        Assert.Equal(MemoryStatus.Active, all.Single(m => m.Id == c.Id).Status);
    }

    [Fact]
    public async Task RunAsync_ExportSkill_InstructionNamesTheConsolidatedSkill()
    {
        var (maintenance, _, storage, _, _) = NewScopedMaintenance();
        var a = new Memory.Memory(MemoryType.Lesson, "first rule of the skill", new[] { "x" });
        var b = new Memory.Memory(MemoryType.Lesson, "second rule of the skill", new[] { "x" });
        await storage.SaveAsync(a);
        await storage.SaveAsync(b);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { a.Id.Value, b.Id.Value },
            ExportSkillName = "consolidated-skill",
            ExportSkillDescription = "two rules combined"
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.Contains("consolidated-skill", finding.Result, StringComparison.Ordinal);
        Assert.Contains("two rules combined", finding.Result, StringComparison.Ordinal);
        Assert.Contains("2", finding.Result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ExportSkill_DryRun_GroupsIdsWithoutMutating()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var a = new Memory.Memory(MemoryType.Lesson, "stale rule one", new[] { "rule" });
        var b = new Memory.Memory(MemoryType.Lesson, "stale rule two", new[] { "rule" });
        await storage.SaveAsync(a);
        await storage.SaveAsync(b);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { a.Id.Value, b.Id.Value }
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.Equal(2, finding.MemoryIds.Count);
        Assert.False(finding.Applied);
        Assert.Equal(0, report.Stats.ExportedToSkill);
        Assert.Equal(MemoryStatus.Active, (await service.GetByIdAsync(a.Id))!.Status);
        Assert.Equal(MemoryStatus.Active, (await service.GetByIdAsync(b.Id))!.Status);
    }

    [Fact]
    public async Task RunAsync_ExportSkill_ArchivesMemoryAndCreatesSkill()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var target = new Memory.Memory(MemoryType.Lesson, "Always run tests before commit", new[] { "testing", "workflow" });
        await storage.SaveAsync(target);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { target.Id.Value }
        });

        Assert.Equal(1, report.Stats.ExportedToSkill);
        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.True(finding.Applied);
        Assert.Equal(MaintenanceProposedAction.Archive, finding.ProposedAction);
        Assert.NotNull(finding.Result);
        Assert.Contains("archived", finding.Result!, StringComparison.Ordinal);

        var all = await service.ListAllAsync();
        Assert.Equal(MemoryStatus.Archived, all.Single(m => m.Id == target.Id).Status);
    }

    [Fact]
    public async Task RunAsync_ExportSkill_InstructionIncludesMemoryContentForAgent()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var target = new Memory.Memory(MemoryType.Lesson, "Use kebab-case for all commit messages", new[] { "git", "convention" });
        await storage.SaveAsync(target);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { target.Id.Value }
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.Contains("use-kebab-case-for-all-commit", finding.Result, StringComparison.Ordinal);
        Assert.Equal(1, report.Stats.ExportedToSkill);
    }

    [Fact]
    public async Task RunAsync_ExportSkillDryRun_ListsWithoutMutating()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var target = new Memory.Memory(MemoryType.Lesson, "stale rule", new[] { "rule" });
        await storage.SaveAsync(target);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { target.Id.Value }
        });

        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.False(finding.Applied);
        Assert.Equal(0, report.Stats.ExportedToSkill);
        Assert.Equal(MemoryStatus.Active, (await service.GetByIdAsync(target.Id))!.Status);
    }

    [Fact]
    public async Task RunAsync_ExportSkillUnknownId_CountsSkipped()
    {
        var (maintenance, _, storage, _, _) = NewScopedMaintenance();
        var keep = new Memory.Memory(MemoryType.Fact, "untouched", new[] { "rule" });
        await storage.SaveAsync(keep);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { "01m00000000000000000000000" }
        });

        Assert.Equal(0, report.Stats.ExportedToSkill);
        Assert.Equal(1, report.Stats.Skipped);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task RunAsync_DetectCleanup_EmptyAndStale()
    {
        var (maintenance, _, storage, _, _) = NewScopedMaintenance();
        await storage.SaveAsync(new Memory.Memory(MemoryType.Note, "   ", Array.Empty<string>()));
        var stale = new Memory.Memory(MemoryType.Note, "old", new[] { "x" }, status: MemoryStatus.Archived, createdAt: DateTimeOffset.UtcNow.AddDays(-100), updatedAt: DateTimeOffset.UtcNow.AddDays(-100));
        await storage.SaveAsync(stale);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true,
            StaleDays = 30
        });

        Assert.Contains(report.Findings, f => f.Operation == MaintenanceOperation.Cleanup && f.Reason == "empty content");
        Assert.Contains(report.Findings, f => f.Operation == MaintenanceOperation.Cleanup && f.Reason.Contains("archived"));
    }

    [Fact]
    public async Task RunAsync_DedupExactGroup_Detected()
    {
        var (maintenance, _, storage, _, _) = NewScopedMaintenance();
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Use question tool before any task", new[] { "rule" }));
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "  Use question tool before any task  ", new[] { "rule" }));
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Different content here", new[] { "rule" }));

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true
        });

        var dedup = report.Findings.Where(f => f.Operation == MaintenanceOperation.Dedup).ToList();
        Assert.Single(dedup);
    }

    [Fact]
    public async Task RunAsync_Merged_ScansProjectLocalProjectAndGlobalSeparately()
    {
        var (maintenance, _, storage, globalStorage, localStorage) = NewScopedMaintenance();
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Always check git status before commit", new[] { "git" }));
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "  always check git status before commit ", new[] { "git" }));
        await globalStorage.SaveAsync(new Memory.Memory(MemoryType.Preference, "always run tests before push", new[] { "ci" }));
        await globalStorage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Always run tests before push", new[] { "ci" }));
        await localStorage.SaveAsync(new Memory.Memory(MemoryType.Fact, "scratch note for local shard", new[] { "ci" }));
        await localStorage.SaveAsync(new Memory.Memory(MemoryType.Fact, "scratch note for local SHARD", new[] { "ci" }));

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Merged,
            DryRun = true
        });

        Assert.Equal(6, report.Stats.MemoriesScanned);
        var dedupScopes = report.Findings
            .Where(f => f.Operation == MaintenanceOperation.Dedup)
            .Select(f => f.Scope)
            .ToList();
        Assert.Contains(MaintenanceScope.ProjectLocal, dedupScopes);
        Assert.Contains(MaintenanceScope.Project, dedupScopes);
        Assert.Contains(MaintenanceScope.Global, dedupScopes);
        Assert.Equal(3, dedupScopes.Count);
    }

    [Fact]
    public async Task RunAsync_ScopeLocal_ListsOnlyTheLocalShard()
    {
        var (maintenance, _, storage, globalStorage, localStorage) = NewScopedMaintenance();
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "project only rule", new[] { "rule" }));
        await globalStorage.SaveAsync(new Memory.Memory(MemoryType.Preference, "global only rule", new[] { "rule" }));
        await localStorage.SaveAsync(new Memory.Memory(MemoryType.Fact, "always run tests before push", new[] { "ci" }));
        await localStorage.SaveAsync(new Memory.Memory(MemoryType.Fact, "Always run tests before PUSH", new[] { "ci" }));

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.ProjectLocal,
            DryRun = true
        });

        Assert.Equal(2, report.Stats.MemoriesScanned);
        var dedup = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Dedup);
        Assert.Equal(MaintenanceScope.ProjectLocal, dedup.Scope);
        Assert.StartsWith("dedup:projectlocal:", dedup.Key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ScopeProject_IgnoresGlobalAndLocal()
    {
        var (maintenance, _, storage, globalStorage, localStorage) = NewScopedMaintenance();
        await globalStorage.SaveAsync(new Memory.Memory(MemoryType.Preference, "global only rule", new[] { "rule" }));
        await localStorage.SaveAsync(new Memory.Memory(MemoryType.Fact, "local only note", new[] { "rule" }));

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = true
        });

        Assert.Equal(0, report.Stats.MemoriesScanned);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task RunAsync_ScopeGlobal_ListsOnlyGlobal()
    {
        var (maintenance, _, storage, globalStorage, _) = NewScopedMaintenance();
        await storage.SaveAsync(new Memory.Memory(MemoryType.Preference, "head project rule", new[] { "rule" }));
        await globalStorage.SaveAsync(new Memory.Memory(MemoryType.Preference, "always run tests before push", new[] { "ci" }));
        await globalStorage.SaveAsync(new Memory.Memory(MemoryType.Preference, "Always run tests before PUSH", new[] { "ci" }));

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Global,
            DryRun = true
        });

        Assert.Equal(2, report.Stats.MemoriesScanned);
        var dedup = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.Dedup);
        Assert.Equal(MaintenanceScope.Global, dedup.Scope);
    }

    [Fact]
    public async Task RunAsync_ExportSkill_SavesSkillBeforeArchiving()
    {
        var (maintenance, service, storage, _, _) = NewScopedMaintenance();
        var target = new Memory.Memory(MemoryType.Lesson, "Always run tests before commit", new[] { "testing" });
        await storage.SaveAsync(target);

        var report = await maintenance.RunAsync(new MaintenanceRequest
        {
            Scope = MaintenanceScope.Project,
            DryRun = false,
            Operations = new HashSet<MaintenanceOperation> { MaintenanceOperation.ExportSkill },
            ExportSkillMemoryIds = new HashSet<string> { target.Id.Value },
            ExportSkillName = "test-before-commit",
            ExportSkillDescription = "Always run tests before commit"
        });

        Assert.Equal(1, report.Stats.ExportedToSkill);
        var finding = Assert.Single(report.Findings, f => f.Operation == MaintenanceOperation.ExportSkill);
        Assert.Contains("test-before-commit", finding.Result, StringComparison.Ordinal);
        var all = await service.ListAllAsync();
        Assert.Equal(MemoryStatus.Archived, all.Single(m => m.Id == target.Id).Status);
    }

    private sealed class FakeSkillIndex : ISkillIndex
    {
        public int ItemCount => _items.Count;
        private readonly Dictionary<string, Eling.Core.Skill.Skill> _items = new(StringComparer.Ordinal);

        public Task IndexAsync(Eling.Core.Skill.Skill skill)
        {
            _items[skill.Name] = skill;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string name)
        {
            _items.Remove(name);
            return Task.CompletedTask;
        }

        public Task<Eling.Core.Skill.Skill?> GetByNameAsync(string name)
            => Task.FromResult(_items.GetValueOrDefault(name));

        public Task<IReadOnlyCollection<SkillSearchResult>> SearchAsync(string query, string? origin = null, int limit = 10, bool includeTrashed = false, string? tag = null, string? source = null)
            => Task.FromResult<IReadOnlyCollection<SkillSearchResult>>([]);

        public Task<IReadOnlyList<Eling.Core.Skill.Skill>> ListAsync(bool includeTrashed, string? origin, string sort = "name", string? source = null)
            => Task.FromResult<IReadOnlyList<Eling.Core.Skill.Skill>>(_items.Values.ToList());

        public Task<Eling.Core.Skill.SkillListResult> ListPageAsync(bool includeTrashed, string? origin, string sort, string? source, string? tag, string? query, int offset, int limit)
            => Task.FromResult(new Eling.Core.Skill.SkillListResult(_items.Values.ToList(), _items.Count, _items.Count));

        public Task MarkTrashedAsync(string name, bool trashed) => Task.CompletedTask;

        public Task AdoptExternalScanResultAsync(Eling.Core.Skill.Skill skill, string? bodyPath = null, string? sourceRoot = null)
            => Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, Eling.Core.Skill.Storage.SkillRowPath>> ListPathsAsync()
            => Task.FromResult<IReadOnlyDictionary<string, Eling.Core.Skill.Storage.SkillRowPath>>(
                _items.ToDictionary(
                    k => k.Key,
                    v => new Eling.Core.Skill.Storage.SkillRowPath($"skills/{v.Value.Name}/SKILL.md", string.Empty, null)));

        public Task<bool> IsNameTakenAsync(string name)
            => Task.FromResult(_items.ContainsKey(name));

        public Task RebuildAsync(IEnumerable<Eling.Core.Skill.Skill> skills, IReadOnlySet<string>? carryExternalNames = null)
        {
            _items.Clear();
            foreach (var s in skills) _items[s.Name] = s;
            return Task.CompletedTask;
        }
    }

    private static (MemoryMaintenanceService Maintenance, MemoryService Service, InMemoryMemoryStorage Storage, InMemoryMemoryStorage GlobalStorage, InMemoryMemoryStorage LocalStorage) NewScopedMaintenance()
    {
        var storage = new InMemoryMemoryStorage();
        var index = new InMemoryMemoryIndex();
        var service = new MemoryService(storage, index, new SmartSaveOptions { EnableFuzzyMatch = false });
        var globalStorage = new InMemoryMemoryStorage();
        var globalService = new MemoryService(globalStorage, new InMemoryMemoryIndex(), new SmartSaveOptions { EnableFuzzyMatch = false });
        var localStorage = new InMemoryMemoryStorage();
        var localService = new MemoryService(localStorage, new InMemoryMemoryIndex(), new SmartSaveOptions { EnableFuzzyMatch = false });
        var scoped = new ScopedMemoryService(
            service,
            globalService,
            new MemoryScopePolicy(),
            new MemoryMerger(),
            Directory.GetCurrentDirectory(),
            localService: localService);
        return (new MemoryMaintenanceService(scoped), service, storage, globalStorage, localStorage);
    }
}
