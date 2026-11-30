using System.ComponentModel;
using Eling.Backend.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerRequestsTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerRequestsTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_requests"), Description("List request ids and names in a module or the Scratchpad. Names and ids only — no method, path, headers, or body.")]
    public Task<IReadOnlyList<ApikerRequestName>> RequestsAsync(
        [Description("Module id. Omit to list Scratchpad entries.")] string? moduleId = null,
        [Description("Optional case-insensitive name filter.")] string? name = null,
        CancellationToken ct = default)
    {
        var snapshot = _jsonApikerStore.GetSnapshot();
        IEnumerable<ApikerRequestName> items = moduleId is null
            ? snapshot.ScratchEntries.Select(e => new ApikerRequestName(e.Id, e.Name))
            : snapshot.Requests.Where(r => r.ModuleId == moduleId).Select(r => new ApikerRequestName(r.Id, r.Name));
        if (!string.IsNullOrWhiteSpace(name))
            items = items.Where(r => r.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<IReadOnlyList<ApikerRequestName>>(
            items.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }
}
