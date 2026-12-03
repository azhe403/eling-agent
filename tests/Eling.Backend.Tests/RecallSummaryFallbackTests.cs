using Eling.Backend.Judging;
using Eling.Core.Memory;

namespace Eling.Backend.Tests;

/// <summary>
/// The deterministic digest used when no judge is available: bounded,
/// typed, clipped — and never silent.
/// </summary>
public sealed class RecallSummaryFallbackTests
{
    [Fact]
    public void Build_NonEmpty_ProducesTypedFragments()
    {
        var items = new List<Memory>
        {
            new(MemoryType.Preference, "always run git hygiene"),
            new(MemoryType.Decision, "http bridge stays")
        };

        var paragraphs = RecallSummaryFallback.Build(items);

        var single = Assert.Single(paragraphs);
        Assert.Contains("[Preference] always run git hygiene", single);
        Assert.Contains("[Decision] http bridge stays", single);
    }

    [Fact]
    public void Build_MoreThanTenItems_ReturnsAllFragments()
    {
        var items = Enumerable.Range(0, 15).Select(i => new Memory(MemoryType.Fact, $"fact {i}")).ToList();

        var paragraphs = RecallSummaryFallback.Build(items);

        Assert.Equal(5, paragraphs.Count);
        Assert.Contains(paragraphs, p => p.Contains("fact 10", StringComparison.Ordinal));
        Assert.Contains(paragraphs, p => p.Contains("fact 14", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_LongContent_IsNotClipped()
    {
        var content = new string('y', 500);
        var items = new List<Memory> { new(MemoryType.Fact, content) };

        var paragraphs = RecallSummaryFallback.Build(items);

        var single = Assert.Single(paragraphs);
        Assert.EndsWith(content, single, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_Empty_ReturnsEmpty()
    {
        Assert.Empty(RecallSummaryFallback.Build([]));
    }
}
