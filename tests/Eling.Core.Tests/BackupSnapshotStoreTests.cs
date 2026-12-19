using Eling.Core.Apiker;
using Eling.Core.Backup;
using Eling.Core.Memory;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Tests;

public class BackupSnapshotStoreTests
{
    private static readonly DateTimeOffset FirstExport = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LaterExport = new(2026, 12, 19, 11, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Stamp = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    private const string ModuleId = "01ma00000000000000000000m1";
    private const string RequestId = "01ma00000000000000000000r1";
    private const string EnvironmentId = "01ma00000000000000000000e1";
    private const string PresetId = "preset-abc123";
    private const string MemoryIdText = "01ma00000000000000000000a1";

    [Fact]
    public void Write_LaysOutOneFilePerItemAndAManifest()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));

        var result = store.Write(Payload(), FirstExport);

        Assert.True(result.Changed);
        Assert.Equal(1, result.Counts[BackupExporter.ModulesCountKey]);
        Assert.Equal(1, result.Counts[BackupExporter.MemoriesCountKey]);
        Assert.True(File.Exists(Path.Combine(store.Root, "apiker", "modules", ModuleId + ".json")));
        Assert.True(File.Exists(Path.Combine(store.Root, "apiker", "requests", RequestId + ".json")));
        Assert.True(File.Exists(Path.Combine(store.Root, "apiker", "environments", EnvironmentId + ".json")));
        Assert.True(File.Exists(Path.Combine(store.Root, "apiker", "presets", PresetId + ".json")));
        Assert.True(File.Exists(Path.Combine(store.Root, "memories", MemoryIdText + ".md")));
        Assert.True(File.Exists(Path.Combine(store.Root, BackupSchema.ManifestFileName)));
    }

    [Fact]
    public void Write_UnchangedPayload_ChangesNothingAndKeepsTimestamp()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));

        store.Write(Payload(), FirstExport);
        var second = store.Write(Payload(), LaterExport);

        Assert.False(second.Changed);
        Assert.Equal(0, second.Written);
        Assert.Equal(0, second.Deleted);
        var manifest = store.Read().Manifest;
        Assert.NotNull(manifest);
        Assert.Equal(FirstExport, manifest!.ExportedAt);
    }

    [Fact]
    public void Write_ChangedPayload_UpdatesTimestampAndDeletesStaleFiles()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));

        store.Write(Payload(), FirstExport);
        var withoutPreset = Payload() with { Presets = [] };
        var result = store.Write(withoutPreset, LaterExport);

        Assert.True(result.Changed);
        Assert.Equal(1, result.Deleted);
        Assert.False(File.Exists(Path.Combine(store.Root, "apiker", "presets", PresetId + ".json")));
        Assert.Equal(LaterExport, store.Read().Manifest!.ExportedAt);
    }

    [Fact]
    public void Write_OrderOfSourceListsDoesNotChangeContent()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));
        var payload = Payload();
        var shuffled = payload with
        {
            Apiker = payload.Apiker with
            {
                Modules = [.. payload.Apiker.Modules.Reverse()],
                Requests = [.. payload.Apiker.Requests.Reverse()],
            },
        };

        Assert.Equal(
            BackupExporter.Build(payload).ContentHash,
            BackupExporter.Build(shuffled).ContentHash);
    }

    [Fact]
    public void Read_RoundTripsApikerContent()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));
        var payload = Payload();
        store.Write(payload, FirstExport);

        var contents = store.Read();

        Assert.Empty(contents.Errors);
        var single = Assert.Single(contents.Modules);
        Assert.Equal("Orders", single.Name);
        var request = Assert.Single(contents.Requests);
        Assert.Equal("GET", request.Steps[0].Method);
        Assert.Equal("Dev", Assert.Single(contents.Environments).Name);
        Assert.Equal("Big page", Assert.Single(contents.Presets).Name);
        Assert.Equal(
            BackupExporter.Build(payload with { Memories = [] }).ContentHash,
            BackupExporter.Build(contents.ToPayload() with { Memories = [] }).ContentHash);
    }

    [Fact]
    public void Read_RoundTripsAMemory()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));
        store.Write(Payload(), FirstExport);

        var memory = Assert.Single(store.Read().Memories);

        Assert.Equal(MemoryIdText, memory.Id.Value);
        Assert.Equal(MemoryType.Fact, memory.Type);
        Assert.Equal(MemoryStatus.Active, memory.Status);
        Assert.Equal("Global fact about the machine.", memory.Content);
        Assert.Equal(["backup", "global"], memory.Tags);
    }

    [Fact]
    public void Read_UnparseableFileIsReportedAndSkipped()
    {
        using var workspace = new TempWorkspace();
        var store = new BackupSnapshotStore(workspace.Folder("mirror"));
        store.Write(Payload(), FirstExport);
        File.WriteAllText(Path.Combine(store.Root, "apiker", "modules", "broken.json"), "{not json");

        var contents = store.Read();

        Assert.Single(contents.Errors);
        Assert.Contains("broken.json", contents.Errors[0]);
        Assert.Single(contents.Modules);
    }

    private static BackupPayload Payload() => new(
        new ApikerSnapshot(
            [
                new ApikerModule(ModuleId, "Orders", null, "Order APIs", 0, Stamp, Stamp,
                    [new ApikerHeader("X-Trace", "1", true)]),
            ],
            [
                new ApikerRequest(
                    RequestId,
                    ModuleId,
                    "list orders",
                    [new ApikerHttpStep("http", "GET", "/orders", [], null)],
                    "manual",
                    null,
                    null,
                    Stamp,
                    Stamp,
                    "a/b"),
            ],
            [
                new ApikerEnvironment(EnvironmentId, ModuleId, "Dev", "http://localhost:5000", [], true, Stamp, Stamp),
            ],
            [],
            []),
        [
            new ApikerPreset(PresetId, RequestId, "Big page", "{\"query\":{\"page\":\"5\"}}", Stamp, Stamp),
        ],
        [
            new MemoryRecord(
                MemoryType.Fact,
                "Global fact about the machine.",
                ["backup", "global"],
                source: "test",
                id: MemoryId.Parse(MemoryIdText),
                createdAt: Stamp,
                updatedAt: Stamp),
        ]);
}
