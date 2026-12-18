using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Eling.Desktop.Models;

/// <summary>
/// The request panel's inputs in the dashboard's preset shape - query values,
/// the switched-off names and the body - so a preset saved on either side
/// opens on the other. Reading ignores what the desktop does not show (path
/// variables, form fields, extra query text).
/// </summary>
public sealed record ApikerPanelInputs(
    string? Body,
    IReadOnlyDictionary<string, string> Query,
    IReadOnlySet<string> Off)
{
    public static readonly ApikerPanelInputs Empty = new(
        null,
        new Dictionary<string, string>(),
        new HashSet<string>());

    public static ApikerPanelInputs Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Empty;

            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("query", out var values) && values.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in values.EnumerateObject())
                {
                    query[pair.Name] = pair.Value.ValueKind == JsonValueKind.String
                        ? pair.Value.GetString() ?? ""
                        : pair.Value.ToString();
                }
            }

            var off = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("queryOff", out var switched) && switched.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in switched.EnumerateObject())
                {
                    if (pair.Value.ValueKind == JsonValueKind.True) off.Add(pair.Name);
                }
            }

            var body = root.TryGetProperty("body", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null;
            return new ApikerPanelInputs(body, query, off);
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public static string ToJson(string body, IEnumerable<ApikerQueryRow> rows)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        var off = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.IsEnabled) query[row.Name] = row.Value;
            else off[row.Name] = true;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["body"] = body,
            ["query"] = query,
            ["queryOff"] = off,
        });
    }
}
