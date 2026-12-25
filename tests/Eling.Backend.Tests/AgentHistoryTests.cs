using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using static Eling.Backend.Tests.AgentScriptedGateway;

namespace Eling.Backend.Tests;

public sealed class AgentHistoryTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(1_000)]
    [InlineData(5_000)]
    [InlineData(20_000)]
    [InlineData(60_000)]
    public void Trimming_NeverSeparatesACallFromItsResult(int budget)
    {
        var stored = new List<AgentMessage>();
        for (var turn = 0; turn < 6; turn++)
        {
            stored.Add(new AgentMessage(AgentRole.User, $"question {turn}"));
            for (var step = 0; step < 4; step++)
            {
                stored.AddRange(Step($"{turn}-{step}", results: 2, outputChars: 1_000));
            }

            stored.Add(new AgentMessage(AgentRole.Assistant, $"answer {turn}"));
        }

        stored.Add(new AgentMessage(AgentRole.User, "latest"));
        stored.AddRange(Step("now", results: 2, outputChars: 1_000));

        var prepared = AgentHistory.Prepare(stored, budget);

        AssertSendable(prepared);
        Assert.Equal(AgentRole.User, prepared[0].Role);
        Assert.Contains(prepared, m => m.Text == "latest");
        Assert.Equal("now-1", prepared[^1].ToolCallId);
        if (budget >= 5_000)
        {
            Assert.True(SizeOf(prepared) <= budget);
        }
    }

    [Fact]
    public void Trimming_OfOneHugeTurn_KeepsTheQuestionAndTheLatestStep()
    {
        var stored = new List<AgentMessage> { new(AgentRole.User, "question") };
        for (var step = 0; step < 90; step++)
        {
            stored.AddRange(Step($"{step}", results: 1, outputChars: 30_000));
        }

        var prepared = AgentHistory.Prepare(stored);

        AssertSendable(prepared);
        Assert.True(SizeOf(prepared) <= AgentHistory.DefaultBudgetChars);
        Assert.Equal("question", prepared[0].Text);
        Assert.Equal(30_000, prepared[^1].Text.Length);
    }

    [Fact]
    public void ShortChats_AreSentUnchanged_WhateverTheirMessageCount()
    {
        var stored = Enumerable.Range(0, 200)
            .Select(i => new AgentMessage(i % 2 == 0 ? AgentRole.User : AgentRole.Assistant, $"m{i}"))
            .ToList();

        Assert.Equal(stored.Select(m => m.Text), AgentHistory.Prepare(stored).Select(m => m.Text));
    }

    [Fact]
    public void DamagedChats_AreRepaired()
    {
        var stored = new List<AgentMessage>
        {
            new(AgentRole.Tool, "orphan at the start", "old", "shell"),
            new(AgentRole.User, "one"),
            // Stopped before any result, and an id reused later.
            new(AgentRole.Assistant, "", ToolCalls: [new("a", "shell", "{}"), new("b", "shell", "{\"comm")]),
            new(AgentRole.User, "two"),
            new(AgentRole.Assistant, "", ToolCalls: [new("a", "shell", "{}"), new("c", "shell", "")]),
            new(AgentRole.Tool, "c result", "c", "shell"),
            new(AgentRole.Tool, "a result", "a", "shell"),
            new(AgentRole.Tool, "never declared", "zzz", "shell"),
            new(AgentRole.Assistant, "  "),
            new(AgentRole.User, "three")
        };

        var prepared = AgentHistory.Prepare(stored);

        AssertSendable(prepared);
        Assert.Equal(
            ["one", "", AgentHistory.MissingResult, AgentHistory.MissingResult, "two", "", "a result", "c result", "three"],
            prepared.Select(m => m.Text));
        Assert.All(prepared.SelectMany(m => m.ToolCalls ?? []), c => Assert.Equal("{}", c.ArgumentsJson));
        var ids = prepared.SelectMany(m => m.ToolCalls ?? []).Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    private static IEnumerable<AgentMessage> Step(string id, int results, int outputChars)
    {
        var calls = Enumerable.Range(0, results).Select(i => new ToolCallRequest($"{id}-{i}", "shell", "{}")).ToList();
        yield return new AgentMessage(AgentRole.Assistant, "", ToolCalls: calls);
        foreach (var call in calls)
        {
            yield return new AgentMessage(AgentRole.Tool, new string('x', outputChars), call.Id, call.Name);
        }
    }

    private static int SizeOf(IEnumerable<AgentMessage> messages) => messages.Sum(m => m.Text.Length);
}
