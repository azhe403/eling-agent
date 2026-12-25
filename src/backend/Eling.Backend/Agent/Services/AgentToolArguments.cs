using System.Text.Json;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Checks argument names against the tool's schema. A repeated or misspelled name would let the
/// approval show something other than what runs, because a tool reads the last one and ignores the rest.
/// </summary>
public static class AgentToolArguments
{
    /// <summary>What is wrong, written for the model to correct, or null.</summary>
    public static string? FindProblem(string argumentsJson, string schemaJson, ILogger? logger = null)
    {
        using var arguments = JsonDocument.Parse(argumentsJson);
        using var schema = JsonDocument.Parse(schemaJson);
        try
        {
            return FindProblem(arguments.RootElement, schema.RootElement);
        }
        catch (InvalidOperationException ex)
        {
            // Valid JSON can still hold a name that is no text, such as half of a surrogate pair.
            logger?.LogInformation(ex, "Tool arguments hold a name that cannot be read");
            return "an argument name cannot be read as text.";
        }
    }

    private static string? FindProblem(JsonElement value, JsonElement? schema)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            var items = Child(schema, "items");
            return value.EnumerateArray().Select(item => FindProblem(item, items)).FirstOrDefault(problem => problem is not null);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var known = Child(schema, "properties");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                return $"the argument '{property.Name}' is given more than once.";
            }

            if (known is { } names && !names.TryGetProperty(property.Name, out _))
            {
                var allowed = string.Join(", ", names.EnumerateObject().Select(p => p.Name));
                return $"unknown argument '{property.Name}'. Allowed: {(allowed.Length > 0 ? allowed : "none")}.";
            }

            if (FindProblem(property.Value, Child(known, property.Name)) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static JsonElement? Child(JsonElement? schema, string name) =>
        schema is { ValueKind: JsonValueKind.Object } element
        && element.TryGetProperty(name, out var child)
        && child.ValueKind == JsonValueKind.Object
            ? child
            : null;
}
