using Eling.Backend.Updates;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Updates;

/// <summary>
/// "Later" silences the update offer for the current local day only; a missing or
/// corrupt snooze file never silences anything.
/// </summary>
public sealed class UpdateSnoozeStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-update-snooze-{Guid.NewGuid():N}");

    private string SnoozePath => Path.Combine(_root, "config", UpdateSnoozeStore.FileName);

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

    [Fact]
    public void SnoozeToday_IsSnoozedSameDay_NotTheNextDay()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var store = NewStore(clock);

        Assert.True(store.SnoozeToday());
        Assert.True(store.IsSnoozedToday());

        clock.Now = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);

        Assert.False(store.IsSnoozedToday());
    }

    [Fact]
    public void CorruptSnoozeFile_IsNotSnoozed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SnoozePath)!);
        File.WriteAllText(SnoozePath, "{ not json");

        Assert.False(NewStore(new ManualClock(DateTimeOffset.UtcNow)).IsSnoozedToday());
    }

    [Fact]
    public void MissingSnoozeFile_IsNotSnoozed()
    {
        Assert.False(NewStore(new ManualClock(DateTimeOffset.UtcNow)).IsSnoozedToday());
    }

    [Fact]
    public void SnoozeFile_UsesSnakeCaseWireName()
    {
        var store = NewStore(new ManualClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero)));

        store.SnoozeToday();

        Assert.Contains("\"local_date\": \"2026-12-30\"", File.ReadAllText(SnoozePath));
    }

    private UpdateSnoozeStore NewStore(TimeProvider clock) => new(
        new UserScope(_root),
        NullLogger<UpdateSnoozeStore>.Instance,
        clock);

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
