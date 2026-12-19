using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Eling.Core.Backup;

/// <summary>
/// One deterministic JSON text for a value: camelCase names, nulls omitted,
/// object keys sorted ordinally, two-space indent, LF newlines and a trailing
/// newline. The same value always serializes to the same bytes, which is what
/// makes a mirror diff meaningful and a re-export a no-op.
/// </summary>
public static class CanonicalJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T value)
    {
        var node = JsonSerializer.SerializeToNode(value, Options);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            Sort(node)?.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    public static T? Deserialize<T>(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<T>(json, Options);
    }

    /// <summary>
    /// Rebuilds a node with object properties in ordinal order. Arrays keep
    /// their order: a list in the data (steps, headers) is ordered on purpose.
    /// </summary>
    private static JsonNode? Sort(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                var sorted = new JsonObject();
                foreach (var property in obj.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    // DeepClone detaches the value from its old parent, which
                    // Add would otherwise reject.
                    sorted.Add(property.Key, Sort(property.Value)?.DeepClone());
                }

                return sorted;
            }
            case JsonArray array:
            {
                var sorted = new JsonArray();
                foreach (var element in array)
                {
                    sorted.Add(Sort(element)?.DeepClone());
                }

                return sorted;
            }
            default:
                return node?.DeepClone();
        }
    }
}
