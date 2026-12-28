using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// Reads the known fields of a request payload. The payload is the requester's own
/// text, so each field is checked for its JSON type before it is shown.
/// </summary>
public static class ApprovalPayloadReader
{
    /// <summary>The payload as a JSON object, or null when the text is not one.</summary>
    public static JsonObject? ReadObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            // Not JSON: the card shows the text as it arrived.
            return null;
        }
    }

    /// <summary>The labelled fields a card shows, in the dashboard's order.</summary>
    public static IReadOnlyList<ApprovalPayloadRow> Rows(JsonObject? fields)
    {
        var rows = new List<ApprovalPayloadRow>();
        Add(rows, "Key", Text(fields, "key"));
        Add(rows, "Database", Text(fields, "database") ?? Number(fields, "database"));
        Add(rows, "TTL", Number(fields, "ttlSeconds") is { } ttl ? $"{ttl}s" : null);
        Add(rows, "Persist", Flag(fields, "persist") switch { true => "yes", false => "no", _ => null });
        Add(rows, "Value", Text(fields, "valuePreview"));
        Add(rows, "Verb", Text(fields, "verb"));
        Add(rows, "Row limit", Number(fields, "maxAffectedRows"));
        Add(rows, "Identity", Text(fields, "identity"));
        Add(rows, "Vhost", Text(fields, "vhost"));
        Add(rows, "Target", Text(fields, "target"));
        Add(rows, "Count", Number(fields, "count"));
        return rows;
    }

    /// <summary>The SQL statement as it will run, when the payload carries one.</summary>
    public static string? Sql(JsonObject? fields) => Text(fields, "sql");

    /// <summary>The flag as a bool, or null when the payload leaves it out or types it otherwise.</summary>
    public static bool? Flag(JsonObject? fields, string name) =>
        fields?[name] is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;

    private static void Add(List<ApprovalPayloadRow> rows, string label, string? value)
    {
        if (value is not null) rows.Add(new ApprovalPayloadRow(label, value));
    }

    private static string? Text(JsonObject? fields, string name) =>
        fields?[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrEmpty(text)
            ? text
            : null;

    private static string? Number(JsonObject? fields, string name) =>
        fields?[name] is JsonValue value && value.TryGetValue(out double number)
            ? number.ToString(CultureInfo.InvariantCulture)
            : null;
}
