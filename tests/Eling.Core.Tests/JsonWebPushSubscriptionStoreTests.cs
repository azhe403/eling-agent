using Eling.Core.Notifications;

using Xunit;

namespace Eling.Core.Tests;

public sealed class JsonWebPushSubscriptionStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-web-push-" + Guid.NewGuid().ToString("N"));

    private string StorePath => Path.Combine(_root, "web-push-subscriptions.json");

    private JsonWebPushSubscriptionStore NewStore() => new(StorePath);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static WebPushSubscription Sub(
        string endpoint,
        string p256dh = "p256dh",
        string auth = "auth",
        DateTimeOffset? createdAt = null) => new(
            endpoint,
            p256dh,
            auth,
            "test-browser",
            createdAt ?? DateTimeOffset.UtcNow);

    [Fact]
    public async Task Upsert_ThenList_RoundTrips()
    {
        var store = NewStore();

        await store.UpsertAsync(Sub("https://push.example/1"));

        var listed = Assert.Single(await store.ListAsync());
        Assert.Equal("https://push.example/1", listed.Endpoint);
        Assert.Equal("p256dh", listed.P256dh);
        Assert.Equal("auth", listed.Auth);
    }

    [Fact]
    public async Task Upsert_SameEndpoint_UpdatesInsteadOfDuplicating()
    {
        var store = NewStore();
        var firstSeen = DateTimeOffset.UtcNow.AddMinutes(-5);
        await store.UpsertAsync(Sub("https://push.example/1", "old-key", "old-auth", firstSeen));

        await store.UpsertAsync(Sub("https://push.example/1", "new-key", "new-auth", DateTimeOffset.UtcNow));

        var listed = Assert.Single(await store.ListAsync());
        Assert.Equal("new-key", listed.P256dh);
        Assert.Equal("new-auth", listed.Auth);
        Assert.Equal(firstSeen, listed.CreatedAt);
    }

    [Fact]
    public async Task List_IsNewestFirst()
    {
        var store = NewStore();
        var now = DateTimeOffset.UtcNow;
        await store.UpsertAsync(Sub("https://push.example/old", createdAt: now.AddMinutes(-2)));
        await store.UpsertAsync(Sub("https://push.example/new", createdAt: now));

        var listed = await store.ListAsync();

        Assert.Equal(["https://push.example/new", "https://push.example/old"], listed.Select(s => s.Endpoint));
    }

    [Fact]
    public async Task Remove_DeletesOnlyThatEndpoint()
    {
        var store = NewStore();
        await store.UpsertAsync(Sub("https://push.example/1"));
        await store.UpsertAsync(Sub("https://push.example/2"));

        Assert.True(await store.RemoveAsync("https://push.example/1"));
        Assert.False(await store.RemoveAsync("https://push.example/1"));

        var listed = Assert.Single(await store.ListAsync());
        Assert.Equal("https://push.example/2", listed.Endpoint);
    }

    [Fact]
    public async Task RemoveMany_ReportsHowManyExisted()
    {
        var store = NewStore();
        await store.UpsertAsync(Sub("https://push.example/1"));
        await store.UpsertAsync(Sub("https://push.example/2"));
        await store.UpsertAsync(Sub("https://push.example/3"));

        var removed = await store.RemoveManyAsync(["https://push.example/1", "https://push.example/3", "https://push.example/missing"]);

        Assert.Equal(2, removed);
        var listed = Assert.Single(await store.ListAsync());
        Assert.Equal("https://push.example/2", listed.Endpoint);
    }

    [Fact]
    public async Task CorruptFile_StartsEmpty_DoesNotThrow()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(StorePath, "{ not json");
        var store = NewStore();

        Assert.Empty(await store.ListAsync());
        await store.UpsertAsync(Sub("https://push.example/1"));
        Assert.Single(await store.ListAsync());
    }

    [Fact]
    public async Task ConcurrentWriters_LoseNoSubscriptions()
    {
        var left = NewStore();
        var right = NewStore();

        var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
        {
            var store = i % 2 == 0 ? left : right;
            for (var j = 0; j < 5; j++)
            {
                await store.UpsertAsync(Sub($"https://push.example/{i}-{j}"));
            }
        }));
        await Task.WhenAll(tasks);

        var listed = await left.ListAsync();
        Assert.Equal(100, listed.Count);
        Assert.False(File.Exists(StorePath + ".tmp"));
    }
}
