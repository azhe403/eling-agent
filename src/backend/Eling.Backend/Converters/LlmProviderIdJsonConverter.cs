using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Agent;

namespace Eling.Backend.Converters;

public sealed class LlmProviderIdJsonConverter : JsonConverter<LlmProviderId>
{
    public override LlmProviderId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && LlmProviderId.TryParse(reader.GetString(), out var id)
            ? id
            : throw new JsonException("A provider id must be a ULID string.");

    public override void Write(Utf8JsonWriter writer, LlmProviderId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
