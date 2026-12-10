using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Apiker;

/// <summary>
/// Reads one spec document in whichever format it is: a Postman collection is
/// recognised by its schema marker, everything else is an OpenAPI document.
/// </summary>
public static class ApikerSpecImporter
{
    public static ApikerImportResult Import(string json, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        return LooksLikePostmanCollection(json)
            ? ApikerPostmanImporter.Import(json, logger)
            : ApikerOpenApiImporter.Import(json, logger);
    }

    private static bool LooksLikePostmanCollection(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("info", out var info)
                && info.ValueKind == JsonValueKind.Object
                && info.TryGetProperty("schema", out var schema)
                && schema.ValueKind == JsonValueKind.String
                && (schema.GetString() ?? "").Contains("getpostman.com", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            // Not JSON at all: let the OpenAPI importer report it with its own code.
            return false;
        }
    }
}
