using System.Reactive;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Xunit;

namespace Eling.Desktop.Tests;

public sealed class NotificationCenterViewModelTests
{
    private sealed class FakeNativeToastService : INativeToastService
    {
        public List<(string Title, string Message)> Shown { get; } = [];
        public bool IsSupported { get; set; } = true;
        public string? Failure { get; set; }

        public event Action? Clicked
        {
            add { }
            remove { }
        }

        public Task CheckAsync()
        {
            IsSupported = true;
            return Task.CompletedTask;
        }

        public Task<string?> ShowAsync(string title, string message)
        {
            Shown.Add((title, message));
            return Task.FromResult(Failure);
        }
    }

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

    [Fact]
    public void ApplySnapshot_InactiveAndEnabled_ShowsNativeToast()
    {
        var toasts = new FakeNativeToastService();
        var vm = new NotificationCenterViewModel(
            nativeToasts: toasts,
            isOsToastEnabled: () => true,
            isWindowActive: () => false);

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a")], Unread: 1));

        var shown = Assert.Single(toasts.Shown);
        Assert.Equal("Approval waiting", shown.Title);
        Assert.Equal("A tool wants to run.", shown.Message);
        Assert.True(vm.NativeToastSupported);
    }

    [Fact]
    public void ApplySnapshot_ActiveWindow_DoesNotShowNativeToast()
    {
        var toasts = new FakeNativeToastService();
        var vm = new NotificationCenterViewModel(
            nativeToasts: toasts,
            isOsToastEnabled: () => true,
            isWindowActive: () => true);

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a")], Unread: 1));

        Assert.Empty(toasts.Shown);
        // The in-app toast still shows - the two channels are independent.
        Assert.NotNull(vm.LatestToast);
    }

    [Fact]
    public void ApplySnapshot_Disabled_DoesNotShowNativeToast()
    {
        var toasts = new FakeNativeToastService();
        var vm = new NotificationCenterViewModel(
            nativeToasts: toasts,
            isOsToastEnabled: () => false,
            isWindowActive: () => false);

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a")], Unread: 1));

        Assert.Empty(toasts.Shown);
    }

    [Fact]
    public void ApplySnapshot_ReadEntry_DoesNotShowNativeToast()
    {
        var toasts = new FakeNativeToastService();
        var vm = new NotificationCenterViewModel(
            nativeToasts: toasts,
            isOsToastEnabled: () => true,
            isWindowActive: () => false);

        vm.ApplySnapshot(new NotificationSnapshotDto([Entry("a", DateTimeOffset.UtcNow)], Unread: 0));

        Assert.Empty(toasts.Shown);
    }

    [Fact]
    public void TestNativeToastCommand_ShowsToast()
    {
        var toasts = new FakeNativeToastService();
        var vm = new NotificationCenterViewModel(nativeToasts: toasts);

        vm.TestNativeToastCommand.Execute(Unit.Default);

        Assert.Single(toasts.Shown);
        Assert.Equal("Sent.", vm.TestMessage.Text);
        Assert.DoesNotContain("Windows", toasts.Shown[0].Message);
    }

    [Fact]
    public void TestNativeToastCommand_ThatFails_ShowsTheReason()
    {
        var vm = new NotificationCenterViewModel(nativeToasts: new FakeNativeToastService { Failure = "No service." });

        vm.TestNativeToastCommand.Execute(Unit.Default);

        Assert.True(vm.TestMessage.IsError);
        Assert.Equal("No service.", vm.TestMessage.Text);
    }

    [Fact]
    public async Task Support_IsKnownAfterTheCheck()
    {
        var vm = new NotificationCenterViewModel(nativeToasts: new FakeNativeToastService { IsSupported = false });
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.False(vm.NativeToastSupported);

        await vm.CheckNativeToastsAsync();

        Assert.True(vm.NativeToastSupported);
        Assert.Contains(nameof(vm.NativeToastSupported), changes);
    }

    [Fact]
    public void OsToastEnabled_Set_Persists()
    {
        bool? stored = null;
        var vm = new NotificationCenterViewModel(
            isOsToastEnabled: () => stored ?? false,
            setOsToastEnabled: value => stored = value);

        vm.OsToastEnabled = true;

        Assert.True(stored);
        Assert.True(vm.OsToastEnabled);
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
