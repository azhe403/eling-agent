using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerPresetsTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerPresetsTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_presets"), Description("List preset ids, request ids and names. Ids and names only - never the saved inputs.")]
    public Task<IReadOnlyList<ApikerPresetName>> PresetsAsync(
        [Description("Request id to list only that request's presets.")] string? requestId = null,
        [Description("Optional case-insensitive name filter.")] string? name = null,
        CancellationToken ct = default)
    {
        IEnumerable<ApikerPreset> presets = ApikerPresetsStore.All(_jsonApikerStore.StorageDirectory);
        if (!string.IsNullOrWhiteSpace(requestId))
            presets = presets.Where(p => p.RequestId == requestId);
        if (!string.IsNullOrWhiteSpace(name))
            presets = presets.Where(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<IReadOnlyList<ApikerPresetName>>(
            presets.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new ApikerPresetName(p.Id, p.RequestId, p.Name))
                .ToList());
    }
}
