using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>How a request body is encoded on the wire.</summary>
public enum ApikerBodyType
{
    /// <summary>Sent as application/json.</summary>
    Json,
    /// <summary>Sent as text/plain.</summary>
    Text,
    /// <summary>application/x-www-form-urlencoded, from the fields or the raw text.</summary>
    UrlEncoded,
    /// <summary>multipart/form-data, from the fields.</summary>
    Multipart,
}

/// <summary>One form field of an urlencoded or multipart body.</summary>
public sealed record ApikerFormField(
    string Name,
    string Value,
    bool Enabled = true,
    // Multipart only: Value is a path whose file is sent as this part.
    bool IsFile = false);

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

/// <summary>The wire names of <see cref="ApikerBodyType"/>, shared by the JSON inputs and MCP.</summary>
public static class ApikerBodyTypes
{
    /// <summary>Reads a wire name case-insensitively; null or unknown is null (the old auto behavior).</summary>
    public static ApikerBodyType? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "json" => ApikerBodyType.Json,
        "text" => ApikerBodyType.Text,
        "urlencoded" => ApikerBodyType.UrlEncoded,
        "multipart" => ApikerBodyType.Multipart,
        _ => null,
    };

    /// <summary>The wire name of a type, as the MCP argument and the dashboard JSON spell it.</summary>
    public static string Name(ApikerBodyType type) => type switch
    {
        ApikerBodyType.Json => "json",
        ApikerBodyType.Text => "text",
        ApikerBodyType.UrlEncoded => "urlencoded",
        ApikerBodyType.Multipart => "multipart",
        _ => "json",
    };
}
