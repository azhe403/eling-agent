using Eling.Core.Apiker;
using Eling.Core.Backup;
using Eling.Core.Memory;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Tests;

public class BackupRestorePlannerTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);
    private const string MemoryIdText = "01ma00000000000000000000a1";

    [Fact]
    public void Plan_EmptyLocal_ImportsEverything()
    {
        var backup = Backup();

        var plan = BackupRestorePlanner.Plan(Empty(), backup, includePrune: false);

        Assert.Equal(5, plan.ImportCount);
        Assert.Empty(plan.Conflicts);
        Assert.Empty(plan.Prunable);
        Assert.Equal(0, plan.Identical);
        Assert.True(plan.HasChanges);
    }

    [Fact]
    public void Plan_IdenticalLocal_ImportsNothing()
    {
        var backup = Backup();

        var plan = BackupRestorePlanner.Plan(backup.ToPayload(), backup, includePrune: false);

        Assert.Equal(0, plan.ImportCount);
        Assert.Empty(plan.Conflicts);
        Assert.Equal(5, plan.Identical);
        Assert.False(plan.HasChanges);
    }

    [Fact]
    public void Plan_SameIdDifferentContent_IsAConflictAndLocalWins()
    {
        var backup = Backup();
        var local = Empty() with
        {
            Memories =
            [
                new MemoryRecord(
                    MemoryType.Fact,
                    "Local truth.",
                    id: MemoryId.Parse(MemoryIdText),
                    createdAt: Stamp,
                    updatedAt: Stamp),
            ],
        };

        var plan = BackupRestorePlanner.Plan(local, backup, includePrune: false);

        var conflict = Assert.Single(plan.Conflicts);
        Assert.Equal(BackupSchema.MemoryKind, conflict.Kind);
        Assert.Equal(MemoryIdText, conflict.Id);
        Assert.Empty(plan.MemoriesToImport);
        Assert.Equal(4, plan.ImportCount);
    }

    [Fact]
    public void Plan_PruneIsListedOnlyWhenRequested()
    {
        var backup = Backup();
        var local = backup.ToPayload() with
        {
            Memories =
            [
                .. backup.Memories,
                new MemoryRecord(
                    MemoryType.Fact,
                    "Only local.",
                    id: MemoryId.Parse("01ma00000000000000000000b1"),
                    createdAt: Stamp,
                    updatedAt: Stamp),
            ],
        };

        var withoutPrune = BackupRestorePlanner.Plan(local, backup, includePrune: false);
        var withPrune = BackupRestorePlanner.Plan(local, backup, includePrune: true);

        Assert.Empty(withoutPrune.Prunable);
        var prune = Assert.Single(withPrune.Prunable);
        Assert.Equal(BackupSchema.MemoryKind, prune.Kind);
        Assert.Equal("01ma00000000000000000000b1", prune.Id);
        Assert.Contains("Only local.", prune.Label);
    }

    [Fact]
    public void Plan_IsIdempotent_AfterTheBackupIsApplied()
    {
        var backup = Backup();
        var first = BackupRestorePlanner.Plan(Empty(), backup, includePrune: false);
        Assert.Equal(5, first.ImportCount);

        // Applying every import is exactly "local now equals the backup".
        var second = BackupRestorePlanner.Plan(backup.ToPayload(), backup, includePrune: false);

        Assert.Equal(0, second.ImportCount);
        Assert.Equal(5, second.Identical);
    }

    private static BackupPayload Empty() => new(new ApikerSnapshot([], [], [], [], []), [], []);

    private static BackupContents Backup() => new(
        [new ApikerModule("01ma00000000000000000000m1", "Orders", null, null, 0, Stamp, Stamp)],
        [
            new ApikerRequest(
                "01ma00000000000000000000r1",
                "01ma00000000000000000000m1",
                "list orders",
                [new ApikerHttpStep("http", "GET", "/orders", [], null)],
                "manual",
                null,
                null,
                Stamp,
                Stamp),
        ],
        [new ApikerEnvironment("01ma00000000000000000000e1", "01ma00000000000000000000m1", "Dev", "http://localhost:5000", [], true, Stamp, Stamp)],
        [new ApikerPreset("preset-abc123", "01ma00000000000000000000r1", "Big page", "{}", Stamp, Stamp)],
        [
            new MemoryRecord(
                MemoryType.Fact,
                "Global fact about the machine.",
                ["backup"],
                id: MemoryId.Parse(MemoryIdText),
                createdAt: Stamp,
                updatedAt: Stamp),
        ],
        [],
        null);
}
