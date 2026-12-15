using System.Text.Json;
using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>Resolves the preset a run names into defaults for that run.</summary>
public static class ApikerRunPreset
{
    public static ApikerRunPresetOutcome Resolve(
        IReadOnlyList<ApikerPreset> presets,
        string requestId,
        string preset,
        IReadOnlyDictionary<string, string>? query,
        IReadOnlyDictionary<string, string>? variables,
        string? body,
        ApikerBodyType? bodyType = null,
        IReadOnlyList<ApikerFormField>? formFields = null)
    {
        var found = ApikerPresetsStore.Find(presets, requestId, preset);
        if (found is null)
            return new ApikerRunPresetOutcome(null, "preset_not_found",
                $"preset '{preset}' not found for this request");
        try
        {
            return new ApikerRunPresetOutcome(
                ApikerPresetInputs.Merge(found.Inputs, query, variables, body, bodyType, formFields), null, null);
        }
        catch (JsonException ex)
        {
            return new ApikerRunPresetOutcome(null, "invalid_preset",
                $"preset '{preset}' inputs are not readable JSON: {ex.Message}");
        }
    }
}
