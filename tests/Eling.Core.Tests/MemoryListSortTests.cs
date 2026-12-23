using Eling.Core.Database;
using Eling.Core.Memory;

namespace Eling.Core.Tests;

public class MemoryListSortTests
{
    private static readonly DateTimeOffset Day = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Created and updated disagree on purpose, so a test cannot pass on the wrong column.
    private static readonly Memory.Memory[] Rows =
    [
        Row("old-but-touched", MemoryType.Note, created: 1, updated: 9),
        Row("newest", MemoryType.Fact, created: 5, updated: 5),
        Row("middle", MemoryType.Note, created: 3, updated: 4),
        Row("lesson", MemoryType.Lesson, created: 2, updated: 2),
    ];

    private static Memory.Memory Row(string content, MemoryType type, int created, int updated) =>
        new(type, content, createdAt: Day.AddDays(created), updatedAt: Day.AddDays(updated));

    [Theory]
    [InlineData("updated", SortOrder.Ascending, "old-but-touched,newest,middle,lesson")]
    [InlineData("updated", SortOrder.Descending, "lesson,middle,newest,old-but-touched")]
    [InlineData("created", SortOrder.Ascending, "newest,middle,lesson,old-but-touched")]
    [InlineData("created", SortOrder.Descending, "old-but-touched,lesson,middle,newest")]
    [InlineData("type", SortOrder.Ascending, "newest,lesson,old-but-touched,middle")]
    // The two notes keep most-recent-first: the direction mirrors the column only.
    [InlineData("type", SortOrder.Descending, "old-but-touched,middle,lesson,newest")]
    public void Apply_OrdersByColumnAndDirection(string key, SortOrder order, string expected)
    {
        var sorted = MemoryListSort.Apply(Rows, m => m, key, order);

        Assert.Equal(expected, string.Join(",", sorted.Select(m => m.Content)));
    }

    [Theory]
    [InlineData("created", "created")]
    [InlineData(" TYPE ", "type")]
    [InlineData("updated", "updated")]
    [InlineData(null, "fallback")]
    [InlineData("bogus", "fallback")]
    public void ResolveKey_UnknownValue_AnswersTheFallback(string? value, string expected)
    {
        Assert.Equal(expected, MemoryListSort.ResolveKey(value, "fallback"));
    }
}
