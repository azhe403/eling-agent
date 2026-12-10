using Eling.Core.Logging;

namespace Eling.Core.Tests;

/// <summary>
/// The shared rule behind the watcher-overflow records: the first occurrence of
/// a key in a window is worth a WARN, every repeat inside it is not. A watcher
/// overflow storm repeats one identical record hundreds of times a day, and
/// each repeat hides unrelated signals in the shared log.
/// </summary>
public sealed class RepeatLogLimiterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FirstKeyWarns_RepeatsInsideTheWindowDoNot()
    {
        var clock = new ManualClock(T0);
        var limiter = new RepeatLogLimiter(clock);

        Assert.True(limiter.ShouldWarn("k1"));
        Assert.False(limiter.ShouldWarn("k1"));
        Assert.False(limiter.ShouldWarn("k1"));
    }

    [Fact]
    public void EachKeyHasItsOwnWindow()
    {
        var limiter = new RepeatLogLimiter(new ManualClock(T0));

        Assert.True(limiter.ShouldWarn("k1"));
        Assert.True(limiter.ShouldWarn("k2"));
        Assert.False(limiter.ShouldWarn("k1"));
    }

    [Fact]
    public void AfterTheWindowTheSameKeyWarnsAgain()
    {
        var clock = new ManualClock(T0);
        var limiter = new RepeatLogLimiter(clock);

        Assert.True(limiter.ShouldWarn("k1"));
        clock.Advance(RepeatLogLimiter.DefaultWindow - TimeSpan.FromSeconds(1));
        Assert.False(limiter.ShouldWarn("k1"));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(limiter.ShouldWarn("k1"));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
