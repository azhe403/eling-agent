using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Agent;

namespace Eling.Backend.Converters;

/// <summary>Reads the provider id of a chat file. A damaged id means "no choice", so the chat still opens.</summary>
public sealed class StoredProviderIdJsonConverter : JsonConverter<LlmProviderId?>
{
    public override LlmProviderId? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return LlmProviderId.TryParse(reader.GetString(), out var id) ? id : null;
        }

        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, LlmProviderId? value, JsonSerializerOptions options)
    {
        if (value is { } id)
        {
            writer.WriteStringValue(id.ToString());
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
