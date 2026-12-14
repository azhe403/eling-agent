using Eling.Core.Notifications;

using Xunit;

namespace Eling.Core.Tests;

public sealed class JsonNotificationStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-notifications-" + Guid.NewGuid().ToString("N"));

    private string StorePath => Path.Combine(_root, "notifications.json");

    private JsonNotificationStore NewStore() => new(StorePath);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static NotificationDraft Attention(
        string targetId = "req-1",
        DateTimeOffset? createdAt = null,
        DateTimeOffset? readAt = null) => new(
            "approval_pending",
            NotificationLevel.Warning,
            "Approval waiting",
            "A tool wants to run.",
            "tool-approval",
            Link: "/dashboard/approvals",
            TargetId: targetId,
            DedupeKey: "approval_pending:" + targetId,
            CreatedAt: createdAt,
            ReadAt: readAt);

    private static NotificationDraft Activity(DateTimeOffset at, string title = "Skill catalog changed") => new(
        "activity_skills",
        NotificationLevel.Info,
        title,
        "Topic skills",
        "topic:skills",
        CreatedAt: at,
        ReadAt: at);

    [Fact]
    public async Task Publish_AppendsUnreadEntry_WithUlidId()
    {
        var store = NewStore();

        var entry = await store.PublishAsync(Attention());

        Assert.Null(entry.ReadAt);
        Assert.True(System.Ulid.TryParse(entry.Id, out _));
        var snapshot = await store.ListAsync();
        Assert.Single(snapshot.Notifications);
        Assert.Equal(1, snapshot.Unread);
    }

    [Fact]
    public async Task List_IsNewestFirst_AndRespectsLimitAndUnreadOnly()
    {
        var store = NewStore();
        var baseTime = DateTimeOffset.UtcNow;
        await store.PublishAsync(Activity(baseTime.AddMinutes(-3), "oldest read"));
        await store.PublishAsync(Attention("req-2", baseTime.AddMinutes(-2)));
        await store.PublishAsync(Attention("req-3", baseTime.AddMinutes(-1)));

        var all = await store.ListAsync();
        Assert.Equal(["req-3", "req-2", null], all.Notifications.Select(n => n.TargetId));

        var limited = await store.ListAsync(limit: 2);
        Assert.Equal(2, limited.Notifications.Count);
        Assert.Equal("req-3", limited.Notifications[0].TargetId);

        var unread = await store.ListAsync(unreadOnly: true);
        Assert.Equal(2, unread.Notifications.Count);
        Assert.All(unread.Notifications, n => Assert.Null(n.ReadAt));
        Assert.Equal(2, unread.Unread);
    }

    [Fact]
    public async Task Cap_DropsOldestReadFirst_NeverUnreadWhileReadExists()
    {
        var store = NewStore();
        var baseTime = DateTimeOffset.UtcNow;
        for (var i = 0; i < JsonNotificationStore.MaxEntries; i++)
        {
            await store.PublishAsync(Activity(baseTime.AddSeconds(i), $"activity {i}"));
        }

        await store.PublishAsync(Attention("req-keep", baseTime.AddMinutes(10)));

        var snapshot = await store.ListAsync(limit: JsonNotificationStore.MaxEntries);
        Assert.Equal(JsonNotificationStore.MaxEntries, snapshot.Notifications.Count);
        Assert.Contains(snapshot.Notifications, n => n.TargetId == "req-keep");
        Assert.DoesNotContain(snapshot.Notifications, n => n.Title == "activity 0");
        Assert.Equal(1, snapshot.Unread);
    }

    [Fact]
    public async Task DedupeKey_UpsertsKeepingId_AndClearsRead()
    {
        var store = NewStore();
        var first = await store.PublishAsync(Attention());
        await store.MarkReadAsync([first.Id]);

        var second = await store.PublishAsync(Attention() with { Message = "Still waiting." });

        Assert.Equal(first.Id, second.Id);
        Assert.Null(second.ReadAt);
        Assert.Equal("Still waiting.", second.Message);
        var snapshot = await store.ListAsync();
        Assert.Single(snapshot.Notifications);
        Assert.Equal(1, snapshot.Unread);
    }

    [Fact]
    public async Task MarkRead_And_MarkAllRead_SetReadAt()
    {
        var store = NewStore();
        var first = await store.PublishAsync(Attention("req-1"));
        await store.PublishAsync(Attention("req-2"));

        Assert.True(await store.MarkReadAsync([first.Id]));
        var afterOne = await store.ListAsync();
        Assert.Equal(1, afterOne.Unread);
        Assert.NotNull(afterOne.Notifications.Single(n => n.Id == first.Id).ReadAt);

        await store.MarkAllReadAsync();
        var afterAll = await store.ListAsync();
        Assert.Equal(0, afterAll.Unread);
        Assert.All(afterAll.Notifications, n => Assert.NotNull(n.ReadAt));
    }

    [Fact]
    public async Task Resolve_ByTargetId_RewritesMessage_AndMarksRead()
    {
        var store = NewStore();
        await store.PublishAsync(Attention("req-9"));

        Assert.True(await store.ResolveAsync("req-9", "Approved by a person."));
        Assert.False(await store.ResolveAsync("req-missing", "Nothing to resolve."));

        var entry = Assert.Single((await store.ListAsync()).Notifications);
        Assert.Equal("Approved by a person.", entry.Message);
        Assert.NotNull(entry.ReadAt);
        Assert.Equal(0, (await store.ListAsync()).Unread);
    }

    [Fact]
    public async Task Clear_EmptiesStore()
    {
        var store = NewStore();
        await store.PublishAsync(Attention());

        await store.ClearAsync();

        var snapshot = await store.ListAsync();
        Assert.Empty(snapshot.Notifications);
        Assert.Equal(0, snapshot.Unread);
    }

    [Fact]
    public async Task CorruptFile_StartsEmpty_DoesNotThrow()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(StorePath, "{ not json");
        var store = NewStore();

        var snapshot = await store.ListAsync();

        Assert.Empty(snapshot.Notifications);
        var entry = await store.PublishAsync(Attention());
        Assert.Equal("Approval waiting", entry.Title);
    }

    [Fact]
    public async Task ConcurrentWriters_LoseNoEntries()
    {
        var left = NewStore();
        var right = NewStore();

        var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
        {
            var store = i % 2 == 0 ? left : right;
            for (var j = 0; j < 5; j++)
            {
                await store.PublishAsync(new NotificationDraft(
                    "activity_memory", NotificationLevel.Info, $"writer {i}", $"item {j}", "topic:memory"));
            }
        }));
        await Task.WhenAll(tasks);

        var snapshot = await left.ListAsync(limit: JsonNotificationStore.MaxEntries);
        Assert.Equal(100, snapshot.Notifications.Count);
        Assert.False(File.Exists(StorePath + ".tmp"));
    }
}
