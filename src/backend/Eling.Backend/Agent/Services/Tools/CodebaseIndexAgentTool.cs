using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Mcp.Tools;

namespace Eling.Backend.Agent.Services.Tools;

public sealed class CodebaseIndexAgentTool(CodebaseIndexTool tool, AgentWorkspace? workspace = null) : IAgentTool
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public string Name => "codebase_index";

    public string Description => "Build or refresh the codebase FTS index (incremental by default, cache in the global codebase store).";

    /// <summary>The first index of a workspace adds a database and registers the folder, so it asks; a refresh does not.</summary>
    public async ValueTask<ToolApproval?> GetApprovalAsync(string argumentsJson, CancellationToken ct) =>
        workspace is not null && await workspace.CodebaseIndex.IsIndexInitializedAsync(ct)
            ? null
            : new ToolApproval("Creates a search index of this workspace and registers the folder in Eling.", Name);

    // The tool indexes any root it is given, and registers it so that search finds it.
    public IAgentTool BindTo(AgentWorkspace chatWorkspace) => new CodebaseIndexAgentTool(tool, chatWorkspace);

    public string ParametersJsonSchema => """
    {
      "type": "object",
      "properties": {
        "full": { "type": "boolean", "description": "true = rebuild all chunks, false = incremental by hash (default false)." },
        "paths": { "type": "array", "items": { "type": "string" }, "description": "Optional scope subfolders, e.g. [\"src/backend\"]. Null = whole workspace." }
      }
    }
    """;

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;

        var full = root.TryGetProperty("full", out var fElem) && fElem.GetBoolean();
        string[]? paths = null;
        if (root.TryGetProperty("paths", out var pElem) && pElem.ValueKind == JsonValueKind.Array)
        {
            paths = JsonSerializer.Deserialize<string[]>(pElem.GetRawText(), JsonOptions);
        }

        var response = await tool.IndexWorkspaceAsync(full, paths, workspace?.Root, confineLinks: true, ct);
        return JsonSerializer.Serialize(response, JsonOptions);
    }
}
