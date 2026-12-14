using System.Collections.Concurrent;
using Eling.Core.Notifications;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The activity half of the feed: every topic that goes out on the shared SSE
/// stream is also recorded as a read feed entry, and a broken feed never takes
/// the broadcast down with it.
/// </summary>
public sealed class MemoryChangeBroadcasterNotificationTests
{
    [Fact]
    public async Task Notify_PublishesOneActivity_WithMappedTitle()
    {
        var publisher = new RecordingPublisher();
        var broadcaster = new MemoryChangeBroadcaster(publisher);

        broadcaster.Notify("skills");

        await WaitUntilAsync(() => publisher.Drafts.Count == 1);
        var draft = Assert.Single(publisher.Drafts);
        Assert.Equal("activity_skills", draft.Kind);
        Assert.Equal(NotificationLevel.Info, draft.Level);
        Assert.Equal("Skill catalog changed", draft.Title);
        Assert.Equal("topic:skills", draft.Source);
        Assert.NotNull(draft.ReadAt);
        Assert.Equal(draft.CreatedAt, draft.ReadAt);
    }

    [Fact]
    public async Task Notify_UnknownTopic_FallsBackToTheTopicTitle()
    {
        var publisher = new RecordingPublisher();
        var broadcaster = new MemoryChangeBroadcaster(publisher);

        broadcaster.Notify("something-new");

        await WaitUntilAsync(() => publisher.Drafts.Count == 1);
        Assert.Equal("Activity: something-new", publisher.Drafts.First().Title);
        Assert.Equal("activity_something_new", publisher.Drafts.First().Kind);
    }

    [Fact]
    public async Task Notify_Twice_AppendsTwoActivityEntries()
    {
        var publisher = new RecordingPublisher();
        var broadcaster = new MemoryChangeBroadcaster(publisher);

        broadcaster.Notify("runtimes");
        broadcaster.Notify("runtimes");

        await WaitUntilAsync(() => publisher.Drafts.Count == 2);
        Assert.Equal(2, publisher.Drafts.Count);
    }

    [Fact]
    public async Task PublisherThrows_DoesNotBreakSubscribers()
    {
        var broadcaster = new MemoryChangeBroadcaster(new ThrowingPublisher());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var received = ReceiveOneAsync(broadcaster, cts.Token);
        broadcaster.Notify("runtimes");

        Assert.Equal("runtimes", await received);
    }

    private static async Task<string> ReceiveOneAsync(MemoryChangeBroadcaster broadcaster, CancellationToken ct)
    {
        await foreach (var topic in broadcaster.SubscribeAsync(ct))
        {
            return topic;
        }

        throw new TimeoutException("No topic arrived.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        throw new TimeoutException("The activity notification never reached the publisher.");
    }

    private sealed class RecordingPublisher : INotificationPublisher
    {
        public ConcurrentQueue<NotificationDraft> Drafts { get; } = new();

        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default)
        {
            Drafts.Enqueue(draft);
            return Task.CompletedTask;
        }

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class ThrowingPublisher : INotificationPublisher
    {
        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default) =>
            throw new InvalidOperationException("store is down");

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
