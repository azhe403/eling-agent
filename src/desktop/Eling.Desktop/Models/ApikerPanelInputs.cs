using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Eling.Desktop.Models;

/// <summary>
/// The request panel's inputs in the dashboard's preset shape, so a preset saved on either side
/// opens on the other. Query values are keyed by placeholder name.
/// </summary>
public sealed record ApikerPanelInputs
{
    private static readonly string[] BodyTypes = ["json", "text", "urlencoded", "multipart"];

    public IReadOnlyDictionary<string, string> Path { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();
    public IReadOnlySet<string> Off { get; init; } = new HashSet<string>();
    public IReadOnlyDictionary<string, string> Descriptions { get; init; } = new Dictionary<string, string>();
    public string Body { get; init; } = "";

    /// <summary>How the body is sent; null follows the stored step.</summary>
    public string? BodyType { get; init; }

    public IReadOnlyList<ApikerFormFieldInput> FormFields { get; init; } = [];

    public static ApikerPanelInputs FromStep(ApikerStepDto? step) => new()
    {
        Body = step?.Body ?? "",
        BodyType = step?.BodyType,
        FormFields = step?.FormFields ?? []
    };

    /// <summary>A preset's saved inputs. Text that is not JSON gives empty inputs, and the parse error.</summary>
    public static ApikerPanelInputs Parse(string? json, Action<JsonException>? onError = null)
    {
        var root = ReadObject(json, onError);
        var type = Text(root["bodyType"]);
        return new ApikerPanelInputs
        {
            Path = Strings(root["path"]),
            Query = Strings(root["query"]),
            Off = (root["queryOff"] as JsonObject)?.Where(pair => pair.Value?.GetValueKind() == JsonValueKind.True).Select(pair => pair.Key).ToHashSet() ?? [],
            Descriptions = Strings(root["queryDesc"]),
            Body = Text(root["body"]) ?? "",
            BodyType = BodyTypes.Contains(type) ? type : null,
            FormFields = (root["formFields"] as JsonArray)?.OfType<JsonObject>()
                .Where(field => Text(field["name"]) is not null)
                .Select(field => new ApikerFormFieldInput(
                    Text(field["name"])!,
                    Text(field["value"]) ?? "",
                    field["enabled"]?.GetValueKind() != JsonValueKind.False,
                    field["isFile"]?.GetValueKind() == JsonValueKind.True))
                .ToList() ?? []
        };
    }

    /// <summary>The inputs as JSON. Fields of the saved preset that the desktop does not know stay.</summary>
    public string ToJson(string? savedJson = null)
    {
        var root = ReadObject(savedJson, null);
        root["path"] = Map(Path);
        root["query"] = Map(Query);
        root["queryOff"] = new JsonObject(Off.Order(StringComparer.Ordinal).Select(name => KeyValuePair.Create(name, (JsonNode?)true)));
        root["queryDesc"] = Map(Descriptions);
        root["body"] = Body;
        root["bodyType"] = BodyType;
        root["formFields"] = new JsonArray(FormFields.Select(field => (JsonNode?)new JsonObject
        {
            ["name"] = field.Name,
            ["value"] = field.Value,
            ["enabled"] = field.Enabled,
            ["isFile"] = field.IsFile
        }).ToArray());
        return root.ToJsonString();
    }

    private static JsonObject Map(IReadOnlyDictionary<string, string> values) =>
        new(values.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));

    private static string? Text(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;

    private static Dictionary<string, string> Strings(JsonNode? node) =>
        (node as JsonObject)?.Where(pair => Text(pair.Value) is not null).ToDictionary(pair => pair.Key, pair => Text(pair.Value)!)
        ?? [];

    private static JsonObject ReadObject(string? json, Action<JsonException>? onError)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException ex)
        {
            // Without a listener the text is simply not a preset; there is nothing to keep from it.
            System.Diagnostics.Trace.TraceWarning($"Unreadable Apiker preset inputs: {ex.Message}");
            onError?.Invoke(ex);
            return [];
        }
    }
}
