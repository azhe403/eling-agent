using System.Text.Json;

namespace Eling.Core.Apiker;

/// <summary>
/// Turns a preset's stored dashboard inputs into run defaults: the preset fills
/// query, path variables and body, and explicit arguments override each field.
/// </summary>
public static class ApikerPresetInputs
{
    /// <summary>Merges the preset's inputs with the explicit arguments of one run.</summary>
    public static ApikerPresetValues Merge(
        string inputsJson,
        IReadOnlyDictionary<string, string>? query,
        IReadOnlyDictionary<string, string>? variables,
        string? body,
        ApikerBodyType? bodyType = null,
        IReadOnlyList<ApikerFormField>? formFields = null)
    {
        using var document = JsonDocument.Parse(inputsJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("preset inputs must be a JSON object");

        var switchedOff = TrueNames(root, "queryOff");
        var mergedQuery = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in Pairs(root, "query"))
            if (!switchedOff.Contains(pair.Key)) mergedQuery[pair.Key] = pair.Value;
        foreach (var pair in Text(root, "extra").Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            var name = at < 0 ? pair : pair[..at];
            if (name.Length == 0) continue;
            mergedQuery[name] = at < 0 ? "" : pair[(at + 1)..];
        }
        if (query is not null)
            foreach (var pair in query) mergedQuery[pair.Key] = pair.Value;

        var mergedVariables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in Pairs(root, "path")) mergedVariables[pair.Key] = pair.Value;
        if (variables is not null)
            foreach (var pair in variables) mergedVariables[pair.Key] = pair.Value;

        var presetBody = Text(root, "body");
        return new ApikerPresetValues(
            mergedQuery,
            mergedVariables,
            body ?? (presetBody.Length == 0 ? null : presetBody),
            bodyType ?? ApikerBodyTypes.Parse(Text(root, "bodyType")),
            formFields ?? FormFields(root, "formFields"));
    }

    // Reads the dashboard's body rows; a row without a name is dropped. Null
    // when the inputs carry no formFields at all, so a preset saved before form
    // bodies existed keeps the request's own fields; an explicit empty array clears them.
    private static IReadOnlyList<ApikerFormField>? FormFields(JsonElement root, string property)
        => root.TryGetProperty(property, out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray()
                .Where(row => row.ValueKind == JsonValueKind.Object)
                .Select(row => new ApikerFormField(
                    Text(row, "name").Trim(),
                    Text(row, "value"),
                    !row.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False,
                    row.TryGetProperty("isFile", out var file) && file.ValueKind == JsonValueKind.True))
                .Where(field => field.Name.Length > 0)
                .ToList()
            : null;

    private static IEnumerable<KeyValuePair<string, string>> Pairs(JsonElement root, string property)
        => root.TryGetProperty(property, out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().Select(p => new KeyValuePair<string, string>(p.Name,
                p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString()))
            : [];

    private static HashSet<string> TrueNames(JsonElement root, string property)
        => root.TryGetProperty(property, out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.True)
                .Select(p => p.Name)
                .ToHashSet(StringComparer.Ordinal)
            : [];

    private static string Text(JsonElement root, string property)
        => root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
