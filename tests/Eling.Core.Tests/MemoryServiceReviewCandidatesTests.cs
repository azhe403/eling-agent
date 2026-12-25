using Eling.Core.Memory;
using Eling.Core.Memory.Storage;
using Xunit;

namespace Eling.Core.Tests;

/// <summary>
/// Covers the memories handed to the calling agent for review when no semantic judge
/// ruled on a save.
/// </summary>
public class MemoryServiceReviewCandidatesTests
{
    private const string OldRule = "Child sessions always use the same model as the lead session";

    private const string NewRule = "Child sessions run a cheap model while the lead runs a strong one";

    [Fact]
    public async Task SaveAsync_WithoutJudge_ReturnsRelatedMemoryForReview()
    {
        var service = NewService();
        var old = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, OldRule));

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Equal(SaveAction.Created, result.Action);
        var candidate = Assert.Single(result.ReviewCandidates);
        Assert.Equal(old.Id, candidate.Id);
        Assert.Equal(OldRule, candidate.Content);
    }

    [Fact]
    public async Task SaveAsync_WithoutJudge_IncludesOtherTypes()
    {
        var service = NewService();
        var lesson = await service.SaveAsync(new Memory.Memory(MemoryType.Lesson, OldRule));

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Equal(lesson.Id, Assert.Single(result.ReviewCandidates).Id);
    }

    [Fact]
    public async Task SaveAsync_WithoutJudge_SkipsInactiveMemories()
    {
        var service = NewService();
        var old = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, OldRule));
        await service.UpdateAsync(old.Id, status: MemoryStatus.Superseded);

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Empty(result.ReviewCandidates);
    }

    [Fact]
    public async Task SaveAsync_HeuristicMerge_DoesNotOfferTheMergedMemory()
    {
        var service = NewService();
        await service.SaveAsync(new Memory.Memory(MemoryType.Fact, "Always check git status before commit"));

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Fact, "Always check git status and diff before commit"));

        Assert.Equal(SaveAction.Updated, result.Action);
        Assert.Empty(result.ReviewCandidates);
    }

    [Fact]
    public async Task SaveAsync_ManyRelatedMemories_ReturnsAtMostFive()
    {
        var service = NewService(new SmartSaveOptions { EnableFuzzyMatch = false });
        for (var i = 0; i < 8; i++)
        {
            await service.SaveAsync(new Memory.Memory(MemoryType.Preference, $"{OldRule}, variant{i}"));
        }

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Equal(5, result.ReviewCandidates.Count);
    }

    [Fact]
    public async Task SaveAsync_JudgeFails_ReturnsCandidatesForReview()
    {
        var service = NewService(judge: new FixedJudge(null));
        var old = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, OldRule));

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Contains("judge-failed", result.Reason);
        Assert.Equal(old.Id, Assert.Single(result.ReviewCandidates).Id);
    }

    [Fact]
    public async Task SaveAsync_JudgeRules_ReturnsNoCandidates()
    {
        var verdict = new SemanticJudgement(SemanticRelation.Unrelated, 0.9, "different subjects");
        var service = NewService(judge: new FixedJudge(verdict));
        await service.SaveAsync(new Memory.Memory(MemoryType.Preference, OldRule));

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Contains("judge: unrelated", result.Reason);
        Assert.Empty(result.ReviewCandidates);
    }

    [Fact]
    public async Task SaveAsync_ExactMatch_ReturnsNoCandidates()
    {
        var service = NewService(new SmartSaveOptions { EnableFuzzyMatch = false });
        await service.SaveAsync(new Memory.Memory(MemoryType.Preference, OldRule));
        await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        var result = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Equal(SaveAction.Updated, result.Action);
        Assert.Empty(result.ReviewCandidates);
    }

    [Fact]
    public async Task SaveAsync_WithJudge_ShowsItOnlyTheSameType()
    {
        var judge = new FixedJudge(new SemanticJudgement(SemanticRelation.Unrelated, 0.9, "different subjects"));
        var service = NewService(judge: judge);
        await service.SaveAsync(new Memory.Memory(MemoryType.Lesson, OldRule));
        var preference = await service.SaveAsync(new Memory.Memory(MemoryType.Preference, OldRule + " today"));

        await service.SaveAsync(new Memory.Memory(MemoryType.Preference, NewRule));

        Assert.Equal(preference.Id, Assert.Single(judge.LastCandidates).Id);
    }

    private static MemoryService NewService(SmartSaveOptions? options = null, ISemanticJudge? judge = null)
    {
        var indexPath = Path.Combine(Path.GetTempPath(), $"eling-review-index-{Guid.NewGuid():N}.db");
        return new MemoryService(
            new InMemoryMemoryStorage(),
            new SqliteMemoryIndex(indexPath),
            options ?? new SmartSaveOptions(),
            judge);
    }

    private sealed class FixedJudge(SemanticJudgement? verdict) : ISemanticJudge
    {
        public IReadOnlyCollection<Memory.Memory> LastCandidates { get; private set; } = [];

        public Task<SemanticJudgement> JudgeAsync(
            Memory.Memory incoming,
            IReadOnlyCollection<Memory.Memory> candidates,
            CancellationToken cancellationToken)
        {
            LastCandidates = candidates;
            return verdict is { } ruling
                ? Task.FromResult(ruling)
                : throw new InvalidOperationException("Semantic judge is not configured.");
        }
    }
}
