using Eling.Backend.Apiker;
using Eling.Backend.Approval;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerApprovalChangeWatcherTests : IDisposable
{
    // Long enough that the background loop never ticks; the tests drive CheckOnce.
    private static readonly TimeSpan NoTicks = TimeSpan.FromMinutes(10);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "eling-apiker-watch-" + Guid.NewGuid().ToString("N")[..8]);

    private ApikerApprovalStore Store() => new(_directory);

    private static ApikerApprovalChangeWatcher Watcher(ApikerApprovalStore store) =>
        new(store, new ToolApprovalBroadcaster(), NoTicks, NullLogger<ApikerApprovalChangeWatcher>.Instance);

    [Fact]
    public void HeartbeatOnly_DoesNotSignal()
    {
        var store = Store();
        var request = store.Create("mod-1", "POST", "http://x/a", null, "POST /a", "why", DateTimeOffset.UtcNow);
        using var watcher = Watcher(store);
        watcher.Start();

        store.Heartbeat(request.Id);

        Assert.False(watcher.CheckOnce());
    }

    [Fact]
    public void CreatedRequest_Signals()
    {
        var store = Store();
        using var watcher = Watcher(store);
        watcher.Start();

        store.Create("mod-1", "POST", "http://x/a", null, "POST /a", "why", DateTimeOffset.UtcNow);

        Assert.True(watcher.CheckOnce());
    }

    [Fact]
    public void DecidedRequest_Signals()
    {
        var store = Store();
        var request = store.Create("mod-1", "POST", "http://x/a", null, "POST /a", "why", DateTimeOffset.UtcNow);
        using var watcher = Watcher(store);
        watcher.Start();

        Assert.True(store.Decide(request.Id, approve: true));

        Assert.True(watcher.CheckOnce());
    }

    [Fact]
    public async Task PendingRequestWhoseAgentDied_ExpiresAndSignals()
    {
        var store = Store();
        // Still fresh when the watcher takes its baseline, even on a loaded machine; stale after the delay.
        var request = store.Create(
            "mod-1", "POST", "http://x/a", null, "POST /a", "why",
            DateTimeOffset.UtcNow - ApikerApprovalStore.StaleAfter + TimeSpan.FromSeconds(4));
        using var watcher = Watcher(store);
        watcher.Start();
        await Task.Delay(TimeSpan.FromSeconds(4.5));

        Assert.True(watcher.CheckOnce());
        Assert.Equal(ApikerApprovalStatus.Expired, store.Find(request.Id)!.Status);
    }

    [Fact]
    public void IdleQueue_DoesNotSignal()
    {
        var store = Store();
        using var watcher = Watcher(store);
        watcher.Start();

        Assert.False(watcher.CheckOnce());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
