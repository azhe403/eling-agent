using Eling.Backend.Notifications;
using Eling.Core.Logging;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The disk half of the notification feed: a write made by any process must
/// reach the owner's SSE subscribers through the file, not only through the
/// in-proc change notifier.
/// </summary>
public sealed class NotificationFileWatcherTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-notif-file-watch-" + Guid.NewGuid().ToString("N"));

    private NotificationBroadcaster _broadcaster = null!;
    private NotificationFileWatcher? _watcher;

    private string StorePath => Path.Combine(_root, "notifications.json");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        var store = new JsonNotificationStore(StorePath);
        _broadcaster = new NotificationBroadcaster(
            ct => store.ListAsync(JsonNotificationStore.MaxEntries, ct: ct),
            NullLogger<NotificationBroadcaster>.Instance);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _watcher?.Dispose();
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine($"notification-file-watch cleanup: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            System.Diagnostics.Debug.WriteLine($"notification-file-watch cleanup: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    [Fact]
    public void WatcherError_FlagsDirtyAndWarnsOncePerWindow()
    {
        // An overflow can drop events, so the store is flagged dirty for the
        // next drain; the warning itself is limited because a storm repeats it.
        var logger = new CapturingLogger<NotificationFileWatcher>();
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        _watcher = new NotificationFileWatcher(_broadcaster, directory: _root, logger: logger, time: clock);
        var overflow = new InternalBufferOverflowException("overflow");

        _watcher.HandleWatcherError(overflow);
        _watcher.HandleWatcherError(overflow);

        Assert.True(_watcher.IsDirtyPending);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Debug);

        clock.Advance(RepeatLogLimiter.DefaultWindow + TimeSpan.FromSeconds(1));
        _watcher.HandleWatcherError(overflow);
        Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Warning));
    }

    [Fact]
    public async Task ExternalStoreWrite_ReachesSubscriberThroughTheWatcher()
    {
        _watcher = new NotificationFileWatcher(
            _broadcaster,
            directory: _root,
            interval: TimeSpan.FromMilliseconds(50));
        _watcher.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var sawInitial = false;
        await foreach (var snapshot in _broadcaster.SubscribeAsync(cts.Token))
        {
            if (!sawInitial)
            {
                Assert.Empty(snapshot.Notifications);
                sawInitial = true;
                // A second store instance writes atomically, like another process
                // would; it has no in-proc notifier, so only the file watcher can
                // wake the subscriber.
                await new JsonNotificationStore(StorePath).PublishAsync(new NotificationDraft(
                    "approval_pending",
                    NotificationLevel.Warning,
                    "Approval waiting",
                    "A tool wants to run.",
                    "tool-approval"));
                continue;
            }

            var entry = Assert.Single(snapshot.Notifications);
            Assert.Equal("Approval waiting", entry.Title);
            return;
        }

        throw new TimeoutException("No notification broadcast arrived through the watcher.");
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}
