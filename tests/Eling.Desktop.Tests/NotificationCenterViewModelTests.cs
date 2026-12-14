using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;
using Xunit;

namespace Eling.Desktop.Tests;

public sealed class NotificationCenterViewModelTests
{
    [Fact]
    public void ApplySnapshot_ReplacesList_AndSetsUnread()
    {
        var vm = new NotificationCenterViewModel();

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a")], Unread: 1));
        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("b")], Unread: 0));

        Assert.Single(vm.Notifications);
        Assert.Equal("b", vm.Notifications[0].Id);
        Assert.Equal(0, vm.UnreadCount);
        Assert.False(vm.HasUnread);
    }

    [Fact]
    public void ApplySnapshot_DedupesById()
    {
        var vm = new NotificationCenterViewModel();

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a"), Entry("a")], Unread: 2));

        Assert.Single(vm.Notifications);
        Assert.Equal(2, vm.UnreadCount);
    }

    [Fact]
    public void ApplySnapshot_RaisesToastForNewAttentionEntry()
    {
        var vm = new NotificationCenterViewModel();

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a")], Unread: 1));

        Assert.NotNull(vm.LatestToast);
        Assert.True(vm.HasToast);
    }

    [Fact]
    public void ApplySnapshot_DoesNotToastForReadEntries()
    {
        var vm = new NotificationCenterViewModel();

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a", DateTimeOffset.UtcNow)], Unread: 0));

        Assert.Null(vm.LatestToast);
    }

    private static ElingNotificationDto Entry(string id, DateTimeOffset? readAt = null) => new(
        id,
        "approval_pending",
        "warning",
        "Approval waiting",
        "A tool wants to run.",
        "tool-approval",
        null,
        null,
        "req-" + id,
        null,
        DateTimeOffset.UtcNow,
        readAt);
}
