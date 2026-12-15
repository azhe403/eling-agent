using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>Writes a body type as its wire name, so the stored snapshot stays readable.</summary>
public sealed class ApikerBodyTypeJsonConverter : JsonConverter<ApikerBodyType>
{
    public override ApikerBodyType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => ApikerBodyTypes.Parse(reader.GetString()) ?? ApikerBodyType.Json,
            // A number can only come from an interim build; old data has no value at all.
            JsonTokenType.Number => reader.GetInt32() switch
            {
                1 => ApikerBodyType.Text,
                2 => ApikerBodyType.UrlEncoded,
                3 => ApikerBodyType.Multipart,
                _ => ApikerBodyType.Json,
            },
            JsonTokenType.Null => ApikerBodyType.Json,
            _ => throw new JsonException("body type must be a string"),
        };

    public override void Write(Utf8JsonWriter writer, ApikerBodyType value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ApikerBodyTypes.Name(value));
}
