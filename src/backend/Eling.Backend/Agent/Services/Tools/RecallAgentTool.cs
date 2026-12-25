using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;
using Eling.Backend.Mcp.Tools;

namespace Eling.Backend.Agent.Services.Tools;

public sealed class RecallAgentTool(RecallTool tool) : IAgentTool
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public string Name => "recall";

    public string Description =>
        "Hydrate context on demand at any point in a conversation. On the first user turn of a session and on every topic/step transition, call this with a BROAD topic set — the current message's topics plus standing rules, preferences, decisions, lessons and known gotchas, workflow facts, and recently touched work — passed as the top-level topics array (the legacy context: { topics: [...] } wrapper is still accepted). Every response also carries standingMemories, a topic-independent baseline of standing rules/preferences, standing decisions, and lessons; read it even when your topic call was narrow. A memory appears once across recallMemories, standingMemories and recentMemories, in that order. When topic recall exceeds the limit, the response also carries recallSummary — an index of the overflowing items grouped per memory type, one '<id> <excerpt>' line each (pass summarizeOverflow: false to skip). If stats.recallCount comes back 0, the call was mis-shaped or matched nothing: re-issue before answering. Returns topic-relevant full memories (search-based recall), the most recently updated active memories, the standing baseline, the overflow digest, outstanding intentions, project-scope posture, codebase status, and lightweight stats. When present, `projectDigest` carries the full per-project Markdown digest from the canonical local shard; read it at session start as the human-readable state of the project.";

    public ValueTask<ToolApproval?> GetApprovalAsync(string argumentsJson, CancellationToken ct) => ToolApproval.NotNeeded;

    public IAgentTool BindTo(AgentWorkspace workspace) => new RecallAgentTool(workspace.RecallTool);

    public string ParametersJsonSchema => """
    {
      "type": "object",
      "properties": {
        "context": {
          "type": "object",
          "description": "Legacy wrapper kept for older clients. Prefer the top-level topics and filePath; project is ignored.",
          "properties": {
            "filePath": { "type": "string" },
            "project": { "type": "string" },
            "topics": { "type": "array", "items": { "type": "string" } }
          }
        },
        "recallLimit": { "type": "integer", "description": "Max recalled memories (default -1, -1 = unlimited and no recallSummary). Suggested: 20 — the top 20 arrive in full and every further relevant hit is listed as one line in recallSummary." },
        "recentLimit": { "type": "integer", "description": "Max recent memories (default 10)." },
        "scope": { "type": "string", "description": "project | global | merged (default merged)." },
        "topics": {
          "type": "array",
          "items": { "type": "string" },
          "description": "Topics to search for: the primary way to pass them. When non-empty, replaces context.topics."
        },
        "filePath": {
          "type": "string",
          "description": "File the agent is working on; matched against file-pattern intentions. Optional."
        },
        "summarizeOverflow": {
          "type": "boolean",
          "description": "List recall items beyond recallLimit in recallSummary (default true). Set false to skip for minimum latency."
        }
      }
    }
    """;

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;

        RecallContextInput? context = null;
        if (root.TryGetProperty("context", out var ctxElem) && ctxElem.ValueKind == JsonValueKind.Object)
        {
            context = JsonSerializer.Deserialize<RecallContextInput>(ctxElem.GetRawText(), JsonOptions);
        }

        var recallLimit = root.TryGetProperty("recallLimit", out var rlElem) && rlElem.TryGetInt32(out var rl) ? rl : -1;
        var recentLimit = root.TryGetProperty("recentLimit", out var rcElem) && rcElem.TryGetInt32(out var rc) ? rc : 10;
        var scope = root.TryGetProperty("scope", out var scElem) && scElem.ValueKind == JsonValueKind.String ? scElem.GetString() ?? "merged" : "merged";

        string[]? topics = null;
        if (root.TryGetProperty("topics", out var tElem) && tElem.ValueKind == JsonValueKind.Array)
        {
            topics = tElem.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString())
                .OfType<string>()
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToArray();
        }

        var summarizeOverflow = !root.TryGetProperty("summarizeOverflow", out var sElem)
            || sElem.ValueKind != JsonValueKind.False;

        var filePath = root.TryGetProperty("filePath", out var fpElem) && fpElem.ValueKind == JsonValueKind.String
            ? fpElem.GetString()
            : null;

        var result = await tool.RecallAsync(context, recallLimit, recentLimit, scope, topics, summarizeOverflow, filePath, ct);
        return JsonSerializer.Serialize(result, JsonOptions);
    }
}
