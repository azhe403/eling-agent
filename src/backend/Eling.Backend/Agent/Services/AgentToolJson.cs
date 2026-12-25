using System.Text.Json;

namespace Eling.Backend.Agent.Services;

/// <summary>Reads the two kinds of JSON a tool call carries: the model's arguments and the tool's error envelope.</summary>
public static class AgentToolJson
{
    // An error envelope is one short object; longer output is content, not worth parsing.
    private const int MaxEnvelopeChars = 8_192;

    public static bool IsJsonObject(string text, ILogger? logger = null)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException ex)
        {
            logger?.LogDebug(ex, "Text of {Length} characters is not a JSON object", text.Length);
            return false;
        }
    }

    /// <summary>
    /// True for <c>{ ok: false, error, code }</c> (file tools) and <c>{ error }</c> (shell). Matches the
    /// exact shapes, because a tool may also return the content of a JSON file that has an error field.
    /// </summary>
    public static bool IsErrorEnvelope(string output, ILogger? logger = null)
    {
        if (output.Length > MaxEnvelopeChars || !output.StartsWith('{') || !IsJsonObject(output, logger))
        {
            return false;
        }

        using var document = JsonDocument.Parse(output);
        try
        {
            return IsErrorEnvelope(document.RootElement);
        }
        catch (InvalidOperationException ex)
        {
            // Content with a property name that is no text, such as half of a surrogate pair.
            logger?.LogDebug(ex, "Tool output holds a name that cannot be read");
            return false;
        }
    }

    private static bool IsErrorEnvelope(JsonElement root)
    {
        if (!root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return root.EnumerateObject().Count() switch
        {
            1 => true,
            3 => root.TryGetProperty("code", out _)
                && root.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.False,
            _ => false
        };
    }
}
