using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Core.Database;

namespace Eling.Core.Tests;

public class ElasticsearchDocCountCacheTests
{
    private static readonly DatabaseConnection Connection = DatabaseConnection.Create(
        "test",
        DatabaseProvider.Elasticsearch,
        "http://elasticsearch-test:9200/",
        DatabaseEnvironment.Development);

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Counts every batch it receives; each name counts as its length, so the values are checkable.</summary>
    private sealed class FakeCounter
    {
        public List<string[]> Batches { get; } = [];

        public Func<Task>? Gate { get; set; }

        public bool Fail { get; set; }

        public async Task<IReadOnlyDictionary<string, long>> CountAsync(
            DatabaseConnection connection,
            IReadOnlyList<string> indices,
            CancellationToken ct)
        {
            Batches.Add(indices.ToArray());
            if (Gate is { } gate) await gate();
            if (Fail) throw new InvalidOperationException("cluster said no");
            return indices.ToDictionary(name => name, name => (long)name.Length);
        }
    }

    [Fact]
    public async Task LargeRequests_AreCountedInBatchesOfAtMostOneHundred()
    {
        var counter = new FakeCounter();
        var cache = new ElasticsearchDocCountCache(counter.CountAsync, new ManualClock(DateTimeOffset.UtcNow));
        var names = Enumerable.Range(0, 250).Select(i => $"app-2026.12.{i:000}").ToArray();

        var counts = await cache.GetAsync(Connection, names, CancellationToken.None);

        Assert.Equal(250, counts.Count);
        Assert.Equal(3, counter.Batches.Count);
        Assert.All(counter.Batches, batch => Assert.True(batch.Length <= ElasticsearchDocCountCache.BatchSize));
    }

    [Fact]
    public async Task ConcurrentRequests_ForTheSameNames_ShareOneQuery()
    {
        var release = new TaskCompletionSource();
        var counter = new FakeCounter { Gate = () => release.Task };
        var cache = new ElasticsearchDocCountCache(counter.CountAsync, new ManualClock(DateTimeOffset.UtcNow));
        var names = new[] { "app-2026.12.23", "app-2026.12.24" };

        var first = cache.GetAsync(Connection, names, CancellationToken.None);
        var second = cache.GetAsync(Connection, names, CancellationToken.None);
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(counter.Batches);
        Assert.Equal(2, (await second).Count);
    }

    [Fact]
    public async Task KeptCounts_ServeAgainWithinFiveMinutes_AndCountAgainAfter()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero));
        var counter = new FakeCounter();
        var cache = new ElasticsearchDocCountCache(counter.CountAsync, clock);
        var names = new[] { "app-2026.12.23" };

        await cache.GetAsync(Connection, names, CancellationToken.None);
        clock.Now = clock.Now.AddMinutes(4);
        await cache.GetAsync(Connection, names, CancellationToken.None);
        Assert.Single(counter.Batches);

        clock.Now = clock.Now.AddMinutes(2);
        await cache.GetAsync(Connection, names, CancellationToken.None);
        Assert.Equal(2, counter.Batches.Count);
    }

    [Fact]
    public async Task Invalidate_DropsOnlyThatConnectionsCounts()
    {
        var counter = new FakeCounter();
        var cache = new ElasticsearchDocCountCache(counter.CountAsync, new ManualClock(DateTimeOffset.UtcNow));
        var names = new[] { "app-2026.12.23" };
        await cache.GetAsync(Connection, names, CancellationToken.None);

        cache.Invalidate("other-connection");
        await cache.GetAsync(Connection, names, CancellationToken.None);
        Assert.Single(counter.Batches);

        cache.Invalidate(Connection.Id);
        await cache.GetAsync(Connection, names, CancellationToken.None);
        Assert.Equal(2, counter.Batches.Count);
    }


    [Fact]
    public async Task ANameTheReplyLeavesOut_GetsNoNumber_NotZero()
    {
        var cache = new ElasticsearchDocCountCache(
            (_, _, _) => Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>()),
            new ManualClock(DateTimeOffset.UtcNow));

        var counts = await cache.GetAsync(Connection, ["app-2026.12.23"], CancellationToken.None);

        Assert.Empty(counts);
    }
    [Fact]
    public async Task AFailedCount_LeavesNoNumber_AndIsNotKept()
    {
        var counter = new FakeCounter { Fail = true };
        var cache = new ElasticsearchDocCountCache(counter.CountAsync, new ManualClock(DateTimeOffset.UtcNow));
        var names = new[] { "app-2026.12.23" };

        var failed = await cache.GetAsync(Connection, names, CancellationToken.None);
        Assert.Empty(failed);

        counter.Fail = false;
        var recovered = await cache.GetAsync(Connection, names, CancellationToken.None);
        Assert.Equal(new Dictionary<string, long> { ["app-2026.12.23"] = 14 }, recovered);
        Assert.Equal(2, counter.Batches.Count);
    }
}
