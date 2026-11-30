using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerModulesTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerModulesTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_modules"), Description("List Apiker module ids and names as a tree. Ids and names only — no descriptions, settings, or request contents.")]
    public Task<IReadOnlyList<ApikerModuleNode>> ModulesAsync(CancellationToken ct = default)
        => Task.FromResult(ApikerTree.Build(_jsonApikerStore.GetSnapshot()));
}
