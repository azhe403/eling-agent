using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.IO;

namespace Eling.Desktop.Models;

/// <summary>JSON formatting of the request body and the response body, as the dashboard does it.</summary>
public static class ApikerJson
{
    private const string Marker = "__apiker_placeholder_";

    /// <summary>The body re-indented, also with unquoted <c>{{variables}}</c>; null when it is not JSON.</summary>
    public static string? Beautify(string text)
    {
        var strict = Strict(text);
        if (strict is not null) return strict;

        var placeholders = new List<string>();
        var rewritten = new StringBuilder();
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString && c == '\\' && i + 1 < text.Length)
            {
                rewritten.Append(c).Append(text[++i]);
                continue;
            }

            if (c == '"') inString = !inString;
            if (!inString && c == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                var end = text.IndexOf("}}", i + 2, System.StringComparison.Ordinal);
                if (end > 0)
                {
                    rewritten.Append('"').Append(Marker).Append(placeholders.Count).Append("__\"");
                    placeholders.Add(text[i..(end + 2)]);
                    i = end + 1;
                    continue;
                }
            }

            rewritten.Append(c);
        }

        var formatted = Strict(rewritten.ToString());
        if (formatted is null) return null;
        for (var index = 0; index < placeholders.Count; index++)
        {
            formatted = formatted.Replace($"\"{Marker}{index}__\"", placeholders[index]);
        }

        return formatted;
    }

    /// <summary>A response body for reading; JSON cut off mid-way is still indented.</summary>
    public static string Pretty(string body)
    {
        var strict = Strict(body);
        if (strict is not null) return strict;
        var trimmed = body.TrimStart();
        return trimmed.StartsWith('{') || trimmed.StartsWith('[') ? Loose(body) : body;
    }

    private static string? Strict(string text)
    {
        var trimmed = text.Trim();
        // Only something shaped like JSON is parsed, so plain text is not an error.
        if (trimmed.Length == 0 || !("{[\"-tfn".Contains(trimmed[0]) || char.IsAsciiDigit(trimmed[0]))) return null;
        try
        {
            using var document = JsonDocument.Parse(trimmed);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                document.RootElement.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"Body is not JSON: {ex.Message}");
            return null;
        }
    }

    /// <summary>Line breaks and indents around the structure outside strings; no data is added or removed.</summary>
    private static string Loose(string text)
    {
        var output = new StringBuilder();
        var indent = 0;
        var inString = false;
        var escaped = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                output.Append(c);
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    output.Append(c);
                    break;
                case '{' or '[':
                    var next = i + 1;
                    while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
                    if (next < text.Length && text[next] == (c == '{' ? '}' : ']'))
                    {
                        output.Append(c).Append(text[next]);
                        i = next;
                        break;
                    }

                    indent++;
                    output.Append(c).Append('\n').Append(' ', indent * 2);
                    break;
                case '}' or ']':
                    indent = System.Math.Max(0, indent - 1);
                    output.Append('\n').Append(' ', indent * 2).Append(c);
                    break;
                case ',':
                    output.Append(",\n").Append(' ', indent * 2);
                    break;
                case ':':
                    output.Append(": ");
                    break;
                default:
                    if (!char.IsWhiteSpace(c)) output.Append(c);
                    break;
            }
        }

        return output.ToString().Trim();
    }
}
