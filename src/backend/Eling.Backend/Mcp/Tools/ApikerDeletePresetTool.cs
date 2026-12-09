using System.ComponentModel;
using Eling.Backend.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerDeletePresetTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerDeletePresetTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_delete_preset"), Description("Delete an Apiker preset by id.")]
    public Task<ApikerPresetResult> DeleteAsync(
        [Description("Preset id.")] string presetId,
        CancellationToken ct = default)
    {
        var deleted = ApikerPresetsStore.Delete(_jsonApikerStore.StorageDirectory, presetId);
        return Task.FromResult(deleted
            ? new ApikerPresetResult(true, null, presetId, null)
            : new ApikerPresetResult(false, "preset not found", null, null));
    }
}
