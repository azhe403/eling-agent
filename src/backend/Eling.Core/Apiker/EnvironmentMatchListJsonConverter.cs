using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>
/// Reads a condition list from any shape it has been stored in: one plain
/// string, an array of strings (both exact matches), or an array of objects.
/// An object carries <c>name</c> and either <c>mode</c>
/// (<c>exact</c>, <c>contains</c>, <c>startsWith</c>, <c>endsWith</c>) or the
/// older <c>contains</c> boolean. Always writes <c>{ name, mode }</c>.
/// </summary>
public sealed class EnvironmentMatchListJsonConverter : JsonConverter<IReadOnlyList<ApikerEnvironmentMatch>>
{
    public override IReadOnlyList<ApikerEnvironmentMatch>? Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.String)
        {
            var single = reader.GetString();
            return string.IsNullOrWhiteSpace(single) ? [] : [new ApikerEnvironmentMatch(single.Trim())];
        }
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("expected an environment name or an array of them");

        var list = new List<ApikerEnvironmentMatch>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var name = reader.GetString();
                if (!string.IsNullOrWhiteSpace(name)) list.Add(new ApikerEnvironmentMatch(name.Trim()));
                continue;
            }
            if (reader.TokenType != JsonTokenType.StartObject) continue;

            string? entryName = null;
            var mode = ApikerMatchMode.Exact;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                var property = reader.GetString();
                reader.Read();
                if (string.Equals(property, "name", StringComparison.OrdinalIgnoreCase))
                {
                    entryName = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                }
                else if (string.Equals(property, "mode", StringComparison.OrdinalIgnoreCase)
                    && reader.TokenType == JsonTokenType.String)
                {
                    mode = ParseMode(reader.GetString());
                }
                else if (string.Equals(property, "contains", StringComparison.OrdinalIgnoreCase)
                    && reader.TokenType is JsonTokenType.True or JsonTokenType.False)
                {
                    // Older files wrote the contains mode as a boolean.
                    if (reader.GetBoolean()) mode = ApikerMatchMode.Contains;
                }
                else
                {
                    reader.Skip();
                }
            }
            if (!string.IsNullOrWhiteSpace(entryName)) list.Add(new ApikerEnvironmentMatch(entryName.Trim(), mode));
        }
        return list;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<ApikerEnvironmentMatch> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var entry in value)
        {
            writer.WriteStartObject();
            writer.WriteString("name", entry.Name);
            writer.WriteString("mode", ModeName(entry.Mode));
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static ApikerMatchMode ParseMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "contains" => ApikerMatchMode.Contains,
        "startswith" => ApikerMatchMode.StartsWith,
        "endswith" => ApikerMatchMode.EndsWith,
        _ => ApikerMatchMode.Exact,
    };

    private static string ModeName(ApikerMatchMode mode) => mode switch
    {
        ApikerMatchMode.Contains => "contains",
        ApikerMatchMode.StartsWith => "startsWith",
        ApikerMatchMode.EndsWith => "endsWith",
        _ => "exact",
    };
}
