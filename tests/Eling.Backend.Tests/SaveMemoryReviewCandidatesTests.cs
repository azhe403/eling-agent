using System.Text.Json;
using Eling.Backend.Dtos;
using Eling.Core.Memory;

namespace Eling.Backend.Tests;

/// <summary>
/// Locks how a save response hands related memories to the calling agent.
/// </summary>
public sealed class SaveMemoryReviewCandidatesTests
{
    [Fact]
    public void From_WithCandidates_CarriesContentAndHint()
    {
        var related = new Memory(MemoryType.Lesson, "older rule");

        var response = SaveMemoryResponse.From(ResultWith(related));

        var candidate = Assert.Single(response.ReviewCandidates!);
        Assert.Equal(related.Id, candidate.Id);
        Assert.Equal("older rule", candidate.Content);
        Assert.False(candidate.ContentTruncated);
        Assert.Contains("consolidate", response.ReviewHint);
    }

    [Fact]
    public void From_ScopedResult_CarriesCandidates()
    {
        var related = new Memory(MemoryType.Lesson, "older rule");
        var saved = new ScopedMemory(new Memory(MemoryType.Preference, "newer rule"), MemoryScopeKind.Global, null);

        var response = SaveMemoryResponse.From(
            new ScopedMemorySaveResult(saved, SaveAction.Created, ReviewCandidates: [related]));

        Assert.Equal(related.Id, Assert.Single(response.ReviewCandidates!).Id);
        Assert.NotNull(response.ReviewHint);
    }

    [Fact]
    public void From_LongCandidate_IsCutAndMarked()
    {
        var related = new Memory(MemoryType.Lesson, new string('x', 1500));

        var candidate = Assert.Single(SaveMemoryResponse.From(ResultWith(related)).ReviewCandidates!);

        Assert.True(candidate.ContentTruncated);
        Assert.Equal(1003, candidate.Content.Length);
    }

    [Fact]
    public void From_WithoutCandidates_OmitsBothFields()
    {
        var json = JsonSerializer.Serialize(SaveMemoryResponse.From(ResultWith()));

        Assert.DoesNotContain("reviewCandidates", json);
        Assert.DoesNotContain("reviewHint", json);
    }

    private static MemorySaveResult ResultWith(params Memory[] candidates)
        => new(new Memory(MemoryType.Preference, "newer rule"), SaveAction.Created, ReviewCandidates: candidates);
}
