using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

/// <summary>What the instance drop-down shows for the last few health round trips.</summary>
public sealed class PingHistoryTests
{
    private static readonly DateTime At = new(2026, 1, 1, 10, 30, 5);

    [Fact]
    public void Without_A_Sample_Nothing_Is_Shown()
    {
        var ping = new PingHistory();

        Assert.Equal("", ping.Text);
        Assert.Equal("", ping.Summary);
    }

    [Fact]
    public void The_Summary_Averages_The_Last_Five()
    {
        var ping = new PingHistory();
        foreach (var ms in new[] { 9000, 10, 20, 30, 40, 50 })
        {
            ping.Add(ms, At);
        }

        Assert.Equal("50 ms", ping.Text);
        Assert.Equal("Ping 50 ms (average 30 ms over 5), checked 10:30:05", ping.Summary);
    }

    [Theory]
    [InlineData(0, "<1 ms", "#9ca3af")]
    [InlineData(300, "300 ms", "#9ca3af")]
    [InlineData(301, "301 ms", "#f59e0b")]
    [InlineData(1001, "1001 ms", "#ef4444")]
    public void A_Slow_Answer_Changes_Color(int ms, string text, string color)
    {
        var ping = new PingHistory();
        ping.Add(ms, At);

        Assert.Equal(text, ping.Text);
        Assert.Equal(color, ping.Color);
    }

    [Fact]
    public void Clear_Forgets_The_Samples()
    {
        var ping = new PingHistory();
        ping.Add(10, At);

        ping.Clear();

        Assert.Equal("", ping.Text);
    }
}
