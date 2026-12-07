using Eling.Backend;
using Eling.Backend.Services;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The disk half of commit-lease realtime: a lease written by any process —
/// especially a peer whose notifier posts to a different dashboard port —
/// must reach the owner's SSE stream through the file, not only through the
/// mutation-side HTTP relay.
/// </summary>
public sealed class CommitLeaseFileWatcherTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-lease-file-watch-" + Guid.NewGuid().ToString("N"));

    private MemoryChangeBroadcaster _broadcaster = null!;
    private CommitLeaseFileWatcher? _watcher;

    private string StorePath => Path.Combine(_root, "commit-leases.json");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _broadcaster = new MemoryChangeBroadcaster();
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
            System.Diagnostics.Debug.WriteLine($"lease-file-watch test cleanup: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            System.Diagnostics.Debug.WriteLine($"lease-file-watch test cleanup: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ExternalStoreWrite_BroadcastsCommitLeaseTopic()
    {
        _watcher = new CommitLeaseFileWatcher(
            _broadcaster,
            directory: _root,
            interval: TimeSpan.FromMilliseconds(50));
        _watcher.Start();

        var received = ReceiveTopicAsync(TimeSpan.FromSeconds(10));

        // The store writes via an atomic temp file + move; mirror that exactly.
        var temp = StorePath + ".tmp";
        await File.WriteAllTextAsync(temp, "{}");
        File.Move(temp, StorePath, overwrite: true);

        Assert.Equal(HttpCoordinatorCommitLeaseChangeNotifier.LeaseTopic, await received);
    }

    private async Task<string> ReceiveTopicAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await foreach (var topic in _broadcaster.SubscribeAsync(cts.Token))
            {
                return topic;
            }
        }
        catch (OperationCanceledException ex)
        {
            TestLogs.Log("lease-file-watch test receive: timed out waiting for a topic.", ex);
        }
        throw new TimeoutException("No commit-lease broadcast arrived within the timeout.");
    }
}
