using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Eling.Desktop.Formatting;

/// <summary>How the Elasticsearch panel reads mappings and writes values.</summary>
public static class EsText
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> ScalarTypeSet =
        ["keyword", "text", "boolean", "long", "integer", "short", "byte", "double", "float", "half_float", "date", "ip"];

    public static string Indented(JsonElement element) =>
        element.ValueKind == JsonValueKind.Undefined ? "" : JsonSerializer.Serialize(element, IndentedJsonOptions);

    public static string Indented<T>(T value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes < 0 ? 0 : bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString(value >= 100 || unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    public static List<string> FieldNames(JsonElement mappings) => Properties(mappings).Select(property => property.Name).ToList();

    public static List<string> DateFieldNames(JsonElement mappings) =>
        Properties(mappings).Where(property => TypeOf(property.Value) == "date").Select(property => property.Name).ToList();

    public static List<string> ScalarFieldNames(JsonElement mappings) =>
        Properties(mappings).Where(property => ScalarTypeSet.Contains(TypeOf(property.Value))).Select(property => property.Name).ToList();

    public static string Cell(JsonElement source, string field) =>
        source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(field, out var value) ? ""
        : value.ValueKind switch
        {
            JsonValueKind.Null => "",
            JsonValueKind.String => value.GetString() ?? "",
            _ => value.GetRawText()
        };

    private static IEnumerable<JsonProperty> Properties(JsonElement mappings) =>
        mappings.ValueKind == JsonValueKind.Object
        && mappings.TryGetProperty("properties", out var properties)
        && properties.ValueKind == JsonValueKind.Object
            ? properties.EnumerateObject()
            : [];

    private static string TypeOf(JsonElement property) =>
        property.ValueKind == JsonValueKind.Object && property.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "";
}
