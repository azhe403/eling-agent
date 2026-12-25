using System.Reflection;
using Eling.Backend.Dtos;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Memory;
using Eling.Core.Recall;
using ModelContextProtocol.Server;

namespace Eling.Backend.Tests;

/// <summary>
/// Keeps the recall response readable for the client: no memory is sent twice,
/// and the tool declares a result size above Claude Code's 50,000 character default.
/// </summary>
public sealed class RecallToolPayloadTests
{
    [Fact]
    public async Task Recall_MemoryInSeveralLists_IsSentOnce()
    {
        var recalled = new Memory(MemoryType.Preference, "recalled");
        var standing = new Memory(MemoryType.Preference, "standing");
        var recent = new Memory(MemoryType.Fact, "recent");
        var result = new RecallResult(
            [Hit(recalled)],
            [Scoped(recalled), Scoped(standing), Scoped(recent)],
            [],
            new RecallStats(3, 3, 0, 1, 3),
            StandingMemories: [Hit(recalled), Hit(standing)]);

        var response = await new RecallTool(new FixedRecallService(result), cwd: Path.GetTempPath())
            .RecallAsync(new RecallContextInput { Topics = ["any"] });

        Assert.Equal("recalled", Assert.Single(response.RecallMemories).Content);
        Assert.Equal("standing", Assert.Single(response.StandingMemories).Content);
        Assert.Equal("recent", Assert.Single(response.RecentMemories).Content);
        Assert.Equal(1, response.Stats.RecentCount);
    }

    [Fact]
    public void Recall_DeclaresItsResultSizeAsANumber()
    {
        var method = typeof(RecallTool).GetMethod(nameof(RecallTool.RecallAsync), BindingFlags.Public | BindingFlags.Instance)!;

        var tool = McpServerTool.Create(method, _ => throw new NotSupportedException());

        Assert.Equal(100_000, tool.ProtocolTool.Meta!["anthropic/maxResultSizeChars"]!.GetValue<double>());
    }

    private static RecallHit Hit(Memory memory) => new(memory, ["porter"], 1.0, 0.0);

    private static ScopedMemory Scoped(Memory memory) => new(memory, MemoryScopeKind.Global);

    private sealed class FixedRecallService(RecallResult result) : IRecallService
    {
        public Task<RecallResult> RecallAsync(
            RecallContext? context,
            int recallLimit = -1,
            int recentLimit = 10,
            string? scope = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }
}
