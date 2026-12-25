using Eling.Backend.Judging;
using Eling.Core.Memory;

namespace Eling.Backend.Tests;

/// <summary>
/// The overflow index: every memory listed once under its type, with a bounded line.
/// </summary>
public sealed class RecallSummaryIndexTests
{
    [Fact]
    public void Build_GroupsByTypeInFixedOrder()
    {
        var note = new Memory(MemoryType.Note, "a note");
        var first = new Memory(MemoryType.Preference, "first rule");
        var second = new Memory(MemoryType.Preference, "second rule");

        var groups = RecallSummaryIndex.Build([note, first, second]);

        Assert.Equal([MemoryType.Preference, MemoryType.Note], groups.Select(g => g.Type));
        Assert.Equal(2, groups[0].Count);
        Assert.Equal([$"{first.Id} first rule", $"{second.Id} second rule"], groups[0].Items);
    }

    [Fact]
    public void Build_ManyMemories_ListsEveryOne()
    {
        var items = Enumerable.Range(0, 400)
            .Select(i => new Memory(MemoryType.Fact, $"fact {i} " + new string('y', 500)))
            .ToList();

        var group = Assert.Single(RecallSummaryIndex.Build(items));

        Assert.Equal(400, group.Count);
        Assert.All(items, item => Assert.Contains(group.Items, line => line.StartsWith(item.Id.ToString(), StringComparison.Ordinal)));
    }

    [Fact]
    public void Build_LongContent_GivesTopRankedMemoriesMoreText()
    {
        var content = string.Join(' ', Enumerable.Repeat("word", 200));
        var items = Enumerable.Range(0, 51).Select(_ => new Memory(MemoryType.Fact, content)).ToList();

        var lines = Assert.Single(RecallSummaryIndex.Build(items)).Items.ToList();

        Assert.InRange(lines[49].Length, 140, 185);
        Assert.InRange(lines[50].Length, 60, 95);
        Assert.EndsWith("...", lines[50]);
    }

    [Fact]
    public void Build_DropsDatedProvenanceAndLineBreaks()
    {
        var memory = new Memory(MemoryType.Preference, "Style rule (user, 2026-11-13): use\n\nnamed records");

        var line = Assert.Single(Assert.Single(RecallSummaryIndex.Build([memory])).Items);

        Assert.Equal($"{memory.Id} Style rule: use named records", line);
    }

    [Fact]
    public void Build_KeepsDatesThatAreContent()
    {
        Assert.EndsWith(
            " Release freeze (2026-12-01 to 2026-12-15) applies",
            LineOf("Release freeze (2026-12-01 to 2026-12-15) applies"));
    }

    [Fact]
    public void Build_CutInsideAnEmoji_LeavesNoHalfCharacter()
    {
        var line = LineOf(new string('a', 149) + "😀 tail");

        Assert.DoesNotContain(line, char.IsSurrogate);
        Assert.EndsWith("a...", line);
    }

    [Fact]
    public void Build_NothingToShow_LeavesOnlyTheId()
    {
        var memory = new Memory(MemoryType.Fact, "(user, 2026-11-13)");

        Assert.Equal(memory.Id.ToString(), Assert.Single(Assert.Single(RecallSummaryIndex.Build([memory])).Items));
    }

    private static string LineOf(string content)
        => Assert.Single(Assert.Single(RecallSummaryIndex.Build([new Memory(MemoryType.Fact, content)])).Items);

    [Fact]
    public void Build_Empty_ReturnsEmpty()
    {
        Assert.Empty(RecallSummaryIndex.Build([]));
    }
}
