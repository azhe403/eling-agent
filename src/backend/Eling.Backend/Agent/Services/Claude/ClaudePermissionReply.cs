using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>The JSON Claude Code expects from its permission tool.</summary>
public static class ClaudePermissionReply
{
    // It is JSON inside a JSON text, not HTML, so quotes and other scripts stay readable for the model.
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="inputJson">The input as it was asked for, returned without any change.</param>
    public static string Allow(string inputJson) => Write(writer =>
    {
        writer.WriteString("behavior", "allow");
        writer.WritePropertyName("updatedInput");
        writer.WriteRawValue(inputJson);
    });

    public static string Deny(string message) => Write(writer =>
    {
        writer.WriteString("behavior", "deny");
        writer.WriteString("message", message);
    });

    private static string Write(Action<Utf8JsonWriter> writeFields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            writer.WriteStartObject();
            writeFields(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
