using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerEnvironmentsTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerEnvironmentsTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_environments"), Description("List environment ids and names per module. Ids and names only — no base URLs or headers.")]
    public Task<IReadOnlyList<ApikerEnvironmentName>> EnvironmentsAsync(
        [Description("Module id to list only that module's environments.")] string? moduleId = null,
        [Description("Optional case-insensitive name filter.")] string? name = null,
        CancellationToken ct = default)
    {
        IEnumerable<ApikerEnvironment> environments = _jsonApikerStore.GetSnapshot().Environments;
        if (!string.IsNullOrWhiteSpace(moduleId))
            environments = environments.Where(e => e.ModuleId == moduleId);
        if (!string.IsNullOrWhiteSpace(name))
            environments = environments.Where(e => e.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<IReadOnlyList<ApikerEnvironmentName>>(
            environments
                .OrderBy(e => e.ModuleId, StringComparer.Ordinal)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => new ApikerEnvironmentName(e.Id, e.ModuleId, e.Name))
                .ToList());
    }
}
