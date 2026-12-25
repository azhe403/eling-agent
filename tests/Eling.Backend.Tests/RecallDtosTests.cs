using System.Text.Json;
using Eling.Backend.Dtos;
using Eling.Core;
using Eling.Core.Memory;
using Eling.Core.Recall;

namespace Eling.Backend.Tests;

public class RecallDtosTests
{
    [Fact]
    public void Serialize_RecallMemory_OmitsStatusAndSearchDiagnostics()
    {
        var hit = new RecallHit(new Memory(MemoryType.Fact, "Test content"), ["porter"], 0.9, 0.1, "or-fallback");

        var json = JsonSerializer.SerializeToElement(RecallMemory.From(hit));

        foreach (var name in new[] { "status", "matchedVia", "porterScore", "trigramScore", "queryMode" })
        {
            Assert.False(json.TryGetProperty(name, out _), name);
        }
    }

    [Fact]
    public void Serialize_RecallResponse_RoundTripsRecallMemories()
    {
        var memory = new Memory(MemoryType.Lesson, "Recall response content", tags: new[] { "workflow" });
        var response = new RecallResponse
        {
            RecallMemories = new[]
            {
                RecallMemory.From(new RecallHit(
                    memory,
                    MatchedVia: new[] { "porter", "trigram" },
                    PorterScore: 1.5,
                    TrigramScore: 0.3)),
            },
        };

        var options = new JsonSerializerOptions();
        options.Converters.Add(new Eling.Backend.Converters.MemoryIdJsonConverter());
        var json = JsonSerializer.Serialize(response, options);
        var deserialized = JsonSerializer.Deserialize<RecallResponse>(json, options);

        Assert.NotNull(deserialized);
        var hit = Assert.Single(deserialized!.RecallMemories);
        Assert.Equal(memory.Id, hit.Id);
        Assert.Equal("Recall response content", hit.Content);
    }
}
