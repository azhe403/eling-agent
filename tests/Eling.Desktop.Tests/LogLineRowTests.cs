using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

/// <summary>
/// The line classifier behind the log viewer's colours and its client-side
/// filter: Serilog text tokens, JSONL level fields, and case-insensitive
/// contains matching.
/// </summary>
public class LogLineRowTests
{
    [Theory]
    [InlineData("2026-12-15 10:00:00 [INF] ok", "info")]
    [InlineData("2026-12-15 10:00:00 [WRN] careful", "warn")]
    [InlineData("2026-12-15 10:00:00 [ERR] broken", "error")]
    [InlineData("2026-12-15 10:00:00 [FTL] gone", "error")]
    [InlineData("2026-12-15 10:00:00 [DBG] detail", "debug")]
    [InlineData("{\"Timestamp\":\"2026-12-15\",\"Level\":\"Warning\",\"Message\":\"w\"}", "warn")]
    [InlineData("{\"Timestamp\":\"2026-12-15\",\"Level\":\"Error\",\"Message\":\"e\"}", "error")]
    [InlineData("no level here", "info")]
    public void LevelOf_ReadsTextTokensAndJsonlLevels(string line, string expected)
        => Assert.Equal(expected, LogLineRow.LevelOf(line));

    [Theory]
    [InlineData("[ERR] boom", "ERROR", true)]
    [InlineData("[ERR] boom", "error", true)]
    [InlineData("[INF] ok", "ERROR", false)]
    [InlineData("[INF] ok", "all", true)]
    [InlineData("[WRN] hmm", "WARN", true)]
    [InlineData("{\"Level\":\"Information\"}", "INFO", true)]
    [InlineData("{\"Level\":\"Information\"}", "ERROR", false)]
    public void MatchesLevel_FollowsTheDashboardRules(string line, string level, bool expected)
        => Assert.Equal(expected, LogLineRow.MatchesLevel(line, level));

    [Theory]
    [InlineData("Something Boom happened", "boom", true)]
    [InlineData("Something happened", "boom", false)]
    [InlineData("anything", "", true)]
    public void MatchesContains_IsCaseInsensitive_AndEmptyKeepsAll(string line, string contains, bool expected)
        => Assert.Equal(expected, LogLineRow.MatchesContains(line, contains));
}
