using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Eling.Desktop.Models;
using Serilog;

namespace Eling.Desktop.Formatting;

/// <summary>
/// Reads the raw JSON arguments of a tool call into readable, complete values.
/// Nothing is shortened: this is what the user approves.
/// </summary>
public static class ToolArguments
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static IReadOnlyList<ToolArgument> Parse(string? argumentsJson, string toolName = "")
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(argumentsJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var arguments = new List<ToolArgument>();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    arguments.Add(new ToolArgument(property.Name, Display(property.Value), ToolName: toolName));
                }

                return arguments
                    .Select((argument, index) => argument with
                    {
                        Occurrence = arguments.Take(index + 1).Count(other => other.Name == argument.Name),
                        Occurrences = arguments.Count(other => other.Name == argument.Name)
                    })
                    .ToList();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: an escape that is not valid text, such as a lone surrogate.
            Log.ForContext(typeof(ToolArguments)).Debug(ex, "Tool arguments are not readable JSON; showing them raw");
        }

        return [new ToolArgument("arguments", argumentsJson)];
    }

    private static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Object or JsonValueKind.Array => JsonSerializer.Serialize(value, PrettyOptions),
        _ => value.GetRawText()
    };
}
