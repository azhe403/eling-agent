using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerScheduleTests
{
    private static ApikerSpecSource Source(
        string id, string kind = "url", bool enabled = false, int? interval = null) =>
        new(id, "m1", kind, kind == "url" ? "https://x/openapi.json" : null, null, "payload.json", null, null,
            0, enabled, interval, null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Fact]
    public void NoSources_IsOffAtTheMinimum()
    {
        Assert.Equal(new ApikerEffectiveSchedule(false, 60), ApikerSchedule.Effective([]));
    }

    [Fact]
    public void AnyEnabledSource_TurnsItOn_WithTheFirstEnabledInterval()
    {
        // Old per-source data can disagree; the first enabled one is the one meant.
        var sources = new[]
        {
            Source("a", interval: 120),
            Source("b", enabled: true, interval: 90),
            Source("c", enabled: true, interval: 180),
        };

        Assert.Equal(new ApikerEffectiveSchedule(true, 90), ApikerSchedule.Effective(sources));
    }

    [Fact]
    public void AllOff_KeepsTheStoredInterval_ForTheNextEnable()
    {
        Assert.Equal(new ApikerEffectiveSchedule(false, 120), ApikerSchedule.Effective([Source("a", interval: 120)]));
    }

    [Fact]
    public void FileSources_DoNotCount()
    {
        Assert.Equal(new ApikerEffectiveSchedule(false, 60), ApikerSchedule.Effective([Source("f", kind: "file", enabled: true, interval: 30)]));
    }

    [Fact]
    public void TheMinimum_IsOneNamedConstant()
    {
        Assert.Equal(60, ApikerSchedule.MinimumIntervalMinutes);
        Assert.Equal(new ApikerEffectiveSchedule(false, ApikerSchedule.MinimumIntervalMinutes), ApikerSchedule.Effective([]));
        Assert.Equal(new ApikerEffectiveSchedule(true, ApikerSchedule.MinimumIntervalMinutes),
            ApikerSchedule.Effective([Source("a", enabled: true, interval: ApikerSchedule.MinimumIntervalMinutes - 1)]));
    }

    [Fact]
    public void BelowTheMinimum_IsRaisedTo60()
    {
        Assert.Equal(new ApikerEffectiveSchedule(true, 60), ApikerSchedule.Effective([Source("a", enabled: true, interval: 5)]));
    }
}
