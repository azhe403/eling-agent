using System.ComponentModel;
using Eling.Backend.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerSavePresetTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerSavePresetTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_save_preset"), Description("Create a named preset for a request's inputs, or update one by presetId. Returns the preset id and name.")]
    public Task<ApikerPresetResult> SaveAsync(
        [Description("Request or Scratchpad entry id the preset belongs to.")] string requestId,
        [Description("Preset name.")] string name,
        [Description("Inputs as a JSON object with path, query, queryOff, extra and body.")] string inputs,
        [Description("Existing preset id to update; omit to create a new one.")] string? presetId = null,
        CancellationToken ct = default)
    {
        var snapshot = _jsonApikerStore.GetSnapshot();
        if (snapshot.Requests.All(r => r.Id != requestId) && snapshot.ScratchEntries.All(e => e.Id != requestId))
            return Task.FromResult(new ApikerPresetResult(false, "request not found", null, null));
        if (string.IsNullOrWhiteSpace(name))
            return Task.FromResult(new ApikerPresetResult(false, "name is required", null, null));
        var cleaned = ApikerPresetsStore.CleanInputs(inputs);
        if (cleaned.Error is not null)
            return Task.FromResult(new ApikerPresetResult(false, cleaned.Error, null, null));

        var now = DateTimeOffset.UtcNow;
        if (presetId is not null)
        {
            if (ApikerPresetsStore.All(_jsonApikerStore.StorageDirectory).All(p => p.Id != presetId))
                return Task.FromResult(new ApikerPresetResult(false, "preset not found", null, null));
            ApikerPresetsStore.Update(_jsonApikerStore.StorageDirectory, presetId, name.Trim(), cleaned.Json, now);
            return Task.FromResult(new ApikerPresetResult(true, null, presetId, name.Trim()));
        }

        // Add appends, so the new preset is the last entry of the returned list.
        var saved = ApikerPresetsStore.Add(
            _jsonApikerStore.StorageDirectory, requestId, name.Trim(), cleaned.Json!, now)[^1];
        return Task.FromResult(new ApikerPresetResult(true, null, saved.Id, saved.Name));
    }
}
