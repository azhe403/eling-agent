using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>
/// Reads a condition list from any shape it has been stored in: one plain
/// string, an array of strings (both exact matches), or an array of
/// <see cref="ApikerEnvironmentMatch"/> objects. Always writes objects.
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
            var contains = false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                var property = reader.GetString();
                reader.Read();
                if (string.Equals(property, "name", StringComparison.OrdinalIgnoreCase))
                    entryName = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                else if (string.Equals(property, "contains", StringComparison.OrdinalIgnoreCase)
                    && reader.TokenType is JsonTokenType.True or JsonTokenType.False)
                    contains = reader.GetBoolean();
                else
                    reader.Skip();
            }
            if (!string.IsNullOrWhiteSpace(entryName)) list.Add(new ApikerEnvironmentMatch(entryName.Trim(), contains));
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
            writer.WriteBoolean("contains", entry.Contains);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}
