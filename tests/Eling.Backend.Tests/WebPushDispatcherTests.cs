using Eling.Backend.Notifications;
using Eling.Core.Notifications;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The attention decision is pure, so the table is tested directly: which
/// entries a frame pushes, and what the dispatcher remembers between frames.
/// </summary>
public sealed class WebPushDispatcherTests
{
    private static ElingNotification Entry(
        string id,
        DateTimeOffset? readAt = null,
        string kind = "approval_pending") => new(
            id,
            kind,
            readAt is null ? NotificationLevel.Warning : NotificationLevel.Info,
            "Approval waiting",
            "A tool wants to run.",
            "tool-approval",
            null,
            "/dashboard/approvals",
            "req-" + id,
            "approval_pending:" + id,
            DateTimeOffset.UtcNow,
            readAt);

    [Fact]
    public void FirstFrame_SeedsWithoutPushing()
    {
        var known = new Dictionary<string, DateTimeOffset?>();

        WebPushDispatcher.Seed(known, [Entry("a"), Entry("b")]);

        Assert.Empty(WebPushDispatcher.SelectNewAttention(known, [Entry("a"), Entry("b")]));
    }

    [Fact]
    public void PushesNewUnreadEntry()
    {
        var known = new Dictionary<string, DateTimeOffset?>();
        WebPushDispatcher.Seed(known, [Entry("a", DateTimeOffset.UtcNow)]);

        var pushes = WebPushDispatcher.SelectNewAttention(
            known,
            [Entry("a", DateTimeOffset.UtcNow), Entry("b")]);

        Assert.Equal("b", Assert.Single(pushes).Id);
    }

    [Fact]
    public void PushesOncePerId()
    {
        var known = new Dictionary<string, DateTimeOffset?>();
        WebPushDispatcher.Seed(known, []);
        Assert.Single(WebPushDispatcher.SelectNewAttention(known, [Entry("a")]));

        Assert.Empty(WebPushDispatcher.SelectNewAttention(known, [Entry("a")]));
        Assert.Empty(WebPushDispatcher.SelectNewAttention(known, [Entry("a")]));
    }

    [Fact]
    public void PushesAgainWhenReadAtIsCleared()
    {
        var known = new Dictionary<string, DateTimeOffset?>();
        WebPushDispatcher.Seed(known, []);
        var unread = Entry("a");
        Assert.Single(WebPushDispatcher.SelectNewAttention(known, [unread]));

        // A person marked it read: nothing to push.
        Assert.Empty(WebPushDispatcher.SelectNewAttention(
            known,
            [unread with { ReadAt = DateTimeOffset.UtcNow }]));

        // A dedupe upsert cleared ReadAt: the condition is back, push again.
        Assert.Single(WebPushDispatcher.SelectNewAttention(known, [unread]));
    }

    [Fact]
    public void DoesNotPushActivityEntries()
    {
        var known = new Dictionary<string, DateTimeOffset?>();
        WebPushDispatcher.Seed(known, []);

        var pushes = WebPushDispatcher.SelectNewAttention(
            known,
            [Entry("activity", DateTimeOffset.UtcNow, "activity_skills")]);

        Assert.Empty(pushes);
    }

    [Fact]
    public void ForgetsIdsNoLongerPresent()
    {
        var known = new Dictionary<string, DateTimeOffset?>();
        WebPushDispatcher.Seed(known, []);
        Assert.Single(WebPushDispatcher.SelectNewAttention(known, [Entry("a")]));

        Assert.Empty(WebPushDispatcher.SelectNewAttention(known, []));

        // Cleared and recreated: it is new again.
        Assert.Single(WebPushDispatcher.SelectNewAttention(known, [Entry("a")]));
    }
}
