using System.Text.Json;
using Eling.Backend.Dtos;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Updates;
using Eling.Core.Recall;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Updates;

/// <summary>
/// The recall response always carries the about block, and the update fields
/// appear only when a newer release is available. The notice path can never
/// break recall itself.
/// </summary>
public sealed class AboutBlockTests : IDisposable
{
    private static readonly UpdateStatus Available = new()
    {
        CurrentVersion = "0.1.0-pre.30",
        LatestVersion = "v0.1.0-pre.32",
        UpdateAvailable = true,
        ReleaseUrl = "https://example.test/pre32",
        CheckedAt = new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero),
        Channel = "prerelease",
    };

    private static readonly UpdateStatus Quiet = new()
    {
        CurrentVersion = "0.1.0-pre.32",
        CheckedAt = new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero),
        Channel = "prerelease",
    };

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-about-block-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    private string NewWorkspace()
    {
        var workspace = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workspace);
        return workspace;
    }

    [Fact]
    public async Task Recall_UpdateAvailable_CarriesAllFields()
    {
        var tool = new RecallTool(new EmptyRecallService(), cwd: NewWorkspace(), updateChecker: new StubChecker(Available));

        var response = await tool.RecallAsync();

        Assert.True(response.About.UpdateAvailable);
        Assert.Equal("v0.1.0-pre.32", response.About.LatestVersion);
        Assert.Equal("https://example.test/pre32", response.About.ReleaseUrl);
        Assert.Contains("install", response.About.InstallHint, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(response.About.OfferHint));
    }

    [Fact]
    public async Task Recall_NoUpdate_AboutPresentWithoutOfferHint()
    {
        var tool = new RecallTool(new EmptyRecallService(), cwd: NewWorkspace(), updateChecker: new StubChecker(Quiet));

        var response = await tool.RecallAsync();
        var about = JsonSerializer.SerializeToElement(response).GetProperty("about");

        Assert.False(response.About.UpdateAvailable);
        Assert.Null(response.About.LatestVersion);
        Assert.Equal("0.1.0-pre.32", response.About.CurrentVersion);
        Assert.False(about.TryGetProperty("offerHint", out _));
        Assert.False(about.TryGetProperty("releaseUrl", out _));
        Assert.True(about.TryGetProperty("updateAvailable", out _));
    }

    [Fact]
    public async Task Recall_WithoutChecker_AboutPresent()
    {
        var tool = new RecallTool(new EmptyRecallService(), cwd: NewWorkspace());

        var response = await tool.RecallAsync();

        Assert.NotNull(response.About);
        Assert.Equal(UpdateChecker.ResolveCurrentVersion(), response.About.CurrentVersion);
        Assert.Null(response.About.LatestVersion);
        Assert.False(response.About.UpdateAvailable);
    }

    [Fact]
    public async Task Recall_CheckerThrows_AboutPresentAndRecallSucceeds()
    {
        var tool = new RecallTool(new EmptyRecallService(), cwd: NewWorkspace(), updateChecker: new ThrowingChecker());

        var response = await tool.RecallAsync();

        Assert.Equal(UpdateChecker.ResolveCurrentVersion(), response.About.CurrentVersion);
        Assert.False(response.About.UpdateAvailable);
    }

    [Fact]
    public async Task Recall_SnoozedToday_OmitsOfferHintOnly()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var snooze = NewSnooze(clock);
        snooze.SnoozeToday();
        var tool = new RecallTool(
            new EmptyRecallService(),
            cwd: NewWorkspace(),
            updateChecker: new StubChecker(Available),
            updateSnooze: snooze);

        var response = await tool.RecallAsync();

        Assert.Null(response.About.OfferHint);
        Assert.True(response.About.UpdateAvailable);
        Assert.Equal("v0.1.0-pre.32", response.About.LatestVersion);
        Assert.Equal("https://example.test/pre32", response.About.ReleaseUrl);
        Assert.False(string.IsNullOrWhiteSpace(response.About.InstallHint));
    }

    [Fact]
    public async Task Recall_SnoozedYesterday_OfferHintIsBackToday()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var snooze = NewSnooze(clock);
        snooze.SnoozeToday();
        clock.Now = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
        var tool = new RecallTool(
            new EmptyRecallService(),
            cwd: NewWorkspace(),
            updateChecker: new StubChecker(Available),
            updateSnooze: snooze);

        var response = await tool.RecallAsync();

        Assert.False(string.IsNullOrWhiteSpace(response.About.OfferHint));
    }

    private UpdateSnoozeStore NewSnooze(TimeProvider clock) => new(
        new UserScope(_root),
        NullLogger<UpdateSnoozeStore>.Instance,
        clock);

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public void FromStatus_QuietStatus_ReturnsNoUpdate()
    {
        var about = AboutDto.FromStatus(Quiet);

        Assert.False(about.UpdateAvailable);
        Assert.Null(about.OfferHint);
    }

    private sealed class EmptyRecallService : IRecallService
    {
        public Task<RecallResult> RecallAsync(
            RecallContext? context,
            int recallLimit = -1,
            int recentLimit = 10,
            string? scope = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new RecallResult([], [], [], new RecallStats(0, 0, 0, 0, 0)));
    }

    private sealed class StubChecker : IUpdateChecker
    {
        private readonly UpdateStatus _status;

        public StubChecker(UpdateStatus status)
        {
            _status = status;
        }

        public Task<UpdateStatus> GetStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_status);

        public Task<UpdateStatus> CheckNowAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_status);
    }

    private sealed class ThrowingChecker : IUpdateChecker
    {
        public Task<UpdateStatus> GetStatusAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("checker down");

        public Task<UpdateStatus> CheckNowAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("checker down");
    }
}
