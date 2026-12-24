using System.Text.Json;
using Eling.Backend.Approval;
using Eling.Core.Approval;
using Eling.Core.Database;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Approval;

/// <summary>
/// The approval change signal: a heartbeat-only rewrite must not notify, while
/// a filed, decided, expired, granted or settings change must.
/// </summary>
public sealed class ToolApprovalChangeWatcherTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "eling-approval-watch-" + Guid.NewGuid().ToString("N")[..8]);

    public ToolApprovalChangeWatcherTests() => Directory.CreateDirectory(_directory);

    private static ToolApprovalRequest Request(
        string status = "pending",
        DateTimeOffset? heartbeat = null,
        DateTimeOffset? decidedAt = null,
        string? approval = null) =>
        new("req-1", "sql", "db.insert", "conn-1", "Local", DatabaseEnvironment.Development, "why", "{}",
            status,
            new DateTimeOffset(2026, 12, 17, 5, 0, 0, TimeSpan.Zero),
            heartbeat ?? new DateTimeOffset(2026, 12, 17, 5, 0, 1, TimeSpan.Zero),
            decidedAt,
            approval);

    private static string Json(ToolApprovalDocument document) => JsonSerializer.Serialize(document, JsonDefaults.Shared);

    [Fact]
    public void AHeartbeatOnlyRewriteKeepsTheSignature()
    {
        var first = new ToolApprovalDocument { Requests = [Request(heartbeat: DateTimeOffset.UtcNow)] };
        var second = new ToolApprovalDocument { Requests = [Request(heartbeat: DateTimeOffset.UtcNow.AddSeconds(3))] };

        Assert.Equal(ToolApprovalSignature.Of(first), ToolApprovalSignature.Of(second));
    }

    [Fact]
    public void FilingDecidingExpiringGrantsAndSettingsChangeTheSignature()
    {
        var baseline = ToolApprovalSignature.Of(new ToolApprovalDocument());
        var filed = ToolApprovalSignature.Of(new ToolApprovalDocument { Requests = [Request()] });
        var decided = ToolApprovalSignature.Of(new ToolApprovalDocument
        {
            Requests = [Request(status: "approved", decidedAt: DateTimeOffset.UtcNow, approval: "auto")],
        });
        var expired = ToolApprovalSignature.Of(new ToolApprovalDocument { Requests = [Request(status: "expired")] });
        var granted = ToolApprovalSignature.Of(new ToolApprovalDocument
        {
            Grants = [new ToolApprovalGrant("conn-1", ["db.insert"], DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow)],
        });
        var settings = ToolApprovalSignature.Of(new ToolApprovalDocument { Settings = new ToolApprovalSettings(90) });

        Assert.NotEqual(baseline, filed);
        Assert.NotEqual(filed, decided);
        Assert.NotEqual(filed, expired);
        Assert.NotEqual(baseline, granted);
        Assert.NotEqual(baseline, settings);
    }

    [Fact]
    public async Task TheWatcherNotifiesOnlyForAMeaningfulChange()
    {
        var path = Path.Combine(_directory, ToolApprovalChangeWatcher.StoreFileName);
        Write(path, new ToolApprovalDocument { Requests = [Request()] });
        var broadcaster = new ToolApprovalBroadcaster();
        using var watcher = new ToolApprovalChangeWatcher(
            broadcaster, _directory, TimeSpan.FromMilliseconds(50), NullLogger<ToolApprovalChangeWatcher>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var frames = broadcaster.SubscribeAsync(cts.Token).GetAsyncEnumerator(cts.Token);

        watcher.Start();
        var pending = frames.MoveNextAsync().AsTask();

        // A heartbeat-only rewrite is the 400 ms noise the watcher must drop.
        Write(path, new ToolApprovalDocument { Requests = [Request(heartbeat: DateTimeOffset.UtcNow.AddSeconds(5))] });
        await Task.Delay(400, cts.Token);
        Assert.False(pending.IsCompleted);

        // A decision is a real change.
        Write(path, new ToolApprovalDocument
        {
            Requests = [Request(status: "approved", decidedAt: DateTimeOffset.UtcNow, approval: "auto")],
        });
        // Awaited directly: the token ends a wait that never comes, and disposing
        // the enumerator mid-wait would hide the real failure.
        Assert.True(await pending);
    }

    [Fact]
    public void AFailedReadStaysPendingSoTheChangeIsNotLost()
    {
        var path = Path.Combine(_directory, ToolApprovalChangeWatcher.StoreFileName);
        Write(path, new ToolApprovalDocument { Requests = [Request()] });
        using var watcher = new ToolApprovalChangeWatcher(new ToolApprovalBroadcaster(), _directory);
        Assert.True(watcher.HasMeaningfullyChanged());
        Write(path, new ToolApprovalDocument { Requests = [Request(status: "expired")] });

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(watcher.HasMeaningfullyChanged());
        }

        Assert.True(watcher.IsDirtyPending);
        Assert.True(watcher.HasMeaningfullyChanged());
    }

    private static void Write(string path, ToolApprovalDocument document)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, Json(document));
        File.Move(temp, path, overwrite: true);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TestLogs.Log($"Could not remove the temp directory {_directory}: {ex.Message}");
        }
    }
}
