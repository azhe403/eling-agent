using Eling.Backend.Bootstrap;

namespace Eling.Backend.Tests;

// Flips process-global lease env vars the dashboard reads live.
[Collection(ElingDataDirCollection.Name)]
public sealed class DashboardLeaseConfigTests
{
    private const string TtlVar = "ELING_DASHBOARD_LEASE_TTL_MS";
    private const string HeartbeatVar = "ELING_DASHBOARD_HEARTBEAT_MS";
    private const string PollVar = "ELING_DASHBOARD_LEASE_POLL_MS";

    private static TimeSpan WithEnv(string name, string? raw, Func<TimeSpan> resolve)
    {
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, raw);
        try
        {
            return resolve();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }

    [Theory]
    [InlineData("1000", 1000)]
    [InlineData("45000", 45000)]
    public void ResolveLeaseTtl_HonoursValidEnv(string raw, int expectedMs)
    {
        var actual = WithEnv(TtlVar, raw, DashboardPort.ResolveLeaseTtl);
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("junk")]
    public void ResolveLeaseTtl_FallsBackTo30Seconds_OnInvalidEnv(string? raw)
    {
        var actual = WithEnv(TtlVar, raw, DashboardPort.ResolveLeaseTtl);
        Assert.Equal(TimeSpan.FromMilliseconds(30000), actual);
    }

    [Fact]
    public void ResolveLeaseTtl_FallsBackTo30Seconds_WhenBelowOneSecond()
    {
        // The store persists TTL in whole seconds; a sub-second value truncates to zero.
        var actual = WithEnv(TtlVar, "999", DashboardPort.ResolveLeaseTtl);
        Assert.Equal(TimeSpan.FromMilliseconds(30000), actual);
    }

    [Fact]
    public void ResolveLeaseHeartbeat_HonoursValidEnv()
    {
        var actual = WithEnv(HeartbeatVar, "7500", DashboardPort.ResolveLeaseHeartbeat);
        Assert.Equal(TimeSpan.FromMilliseconds(7500), actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("junk")]
    public void ResolveLeaseHeartbeat_FallsBackTo5Seconds_OnInvalidEnv(string? raw)
    {
        var actual = WithEnv(HeartbeatVar, raw, DashboardPort.ResolveLeaseHeartbeat);
        Assert.Equal(TimeSpan.FromMilliseconds(5000), actual);
    }

    [Fact]
    public void ResolveLeasePoll_HonoursValidEnv()
    {
        var actual = WithEnv(PollVar, "2500", DashboardPort.ResolveLeasePoll);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("junk")]
    public void ResolveLeasePoll_FallsBackTo2Seconds_OnInvalidEnv(string? raw)
    {
        var actual = WithEnv(PollVar, raw, DashboardPort.ResolveLeasePoll);
        Assert.Equal(TimeSpan.FromMilliseconds(2000), actual);
    }

    [Fact]
    public void TryGetUtcTicks_ReturnsTrue_WithCurrentProcessStartTicks()
    {
        var ok = ProcessStartTime.TryGetUtcTicks(out var ticks);

        Assert.True(ok);
        Assert.True(ticks > 0);
    }
}
