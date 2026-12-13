using Eling.Backend;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Store;

using Xunit;

namespace Eling.Backend.Tests;

public sealed class SkillStoreAutoSyncServiceTests
{
    private sealed class FakeStore : ISkillStoreService
    {
        public int AutoCalls;
        public int AllCalls;
        public int Refreshed = 1;

        public Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default)
        {
            AllCalls++;
            return Task.FromResult(new SkillStoreSyncReport(0, 0, []));
        }

        public Task<SkillStoreSyncReport> SyncAutoAsync(CancellationToken ct = default)
        {
            AutoCalls++;
            return Task.FromResult(new SkillStoreSyncReport(Refreshed, 0, []));
        }

        public Task<string?> GetHeadCommitAsync(string repoKey, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<InstalledStoreSkill>> ListInstalledAsync(
            string? skillsDirectory = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<InstalledStoreSkill>>([]);

        public string ResolveCachePath(string repoKey) => repoKey;

        public Task<int> ProbeAsync(SkillStoreRepository repository, CancellationToken ct = default)
            => Task.FromResult(0);
    }

    private sealed class CountingScanner : ISkillCatalogScanner
    {
        public int Calls;

        public Task<ScanReport> ScanAsync()
        {
            Calls++;
            return Task.FromResult(new ScanReport(0, 2, 0, 0, 0, []));
        }
    }

    [Fact]
    public async Task Tick_syncs_auto_repositories_then_rescans_and_broadcasts()
    {
        var store = new FakeStore();
        var scanner = new CountingScanner();
        var broadcaster = new MemoryChangeBroadcaster();
        var service = new SkillStoreAutoSyncService(store, scanner, broadcaster, TimeSpan.FromMinutes(1));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var received = ReceiveTopicAsync(broadcaster, cts.Token);
        await service.TickAsync(cts.Token);

        Assert.Equal(1, store.AutoCalls);
        Assert.Equal(0, store.AllCalls);
        Assert.Equal(1, scanner.Calls);
        Assert.Equal(SkillChangeTopics.Skills, await received);
    }

    [Fact]
    public async Task Tick_skips_the_rescan_when_nothing_was_fetched()
    {
        var store = new FakeStore { Refreshed = 0 };
        var scanner = new CountingScanner();
        var service = new SkillStoreAutoSyncService(
            store, scanner, new MemoryChangeBroadcaster(), TimeSpan.FromMinutes(1));

        await service.TickAsync();

        Assert.Equal(1, store.AutoCalls);
        Assert.Equal(0, scanner.Calls);
    }

    private static async Task<string> ReceiveTopicAsync(
        MemoryChangeBroadcaster broadcaster, CancellationToken ct)
    {
        await foreach (var item in broadcaster.SubscribeAsync(ct))
        {
            return item;
        }

        throw new TimeoutException("No skills broadcast arrived.");
    }
}
