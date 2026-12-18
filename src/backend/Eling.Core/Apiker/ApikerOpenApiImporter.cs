using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Apiker;

/// <summary>
/// Turns an OpenAPI 3.x JSON document into request drafts. It parses and
/// projects only: it never sends a request and never fetches external refs.
/// </summary>
public static class ApikerOpenApiImporter
{
    private const int MaxSpecBytes = 4 * 1024 * 1024;
    private static readonly string[] Methods = ["get", "post", "put", "patch", "delete", "head", "options"];

    /// <summary>Imports an OpenAPI 3.x JSON document into named request drafts.</summary>
    public static ApikerImportResult Import(string json, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (Encoding.UTF8.GetByteCount(json) > MaxSpecBytes)
                throw Failure("spec_too_large", "the OpenAPI document exceeds the 4 MB cap");

            var root = JsonNode.Parse(json) as JsonObject
                ?? throw Failure("invalid_spec", "the OpenAPI document is not a JSON object");
            // Swagger 2.0 shares enough shape with OpenAPI 3.x for this projection;
            // any other Swagger version is refused by name.
            if (root["swagger"] is JsonNode swagger)
            {
                var swaggerVersion = swagger.GetValue<string>();
                if (swaggerVersion != "2.0")
                    throw Failure("unsupported_version", $"Swagger {swaggerVersion} documents are not supported");
            }
            else
            {
                var version = root["openapi"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(version) || !version.StartsWith("3.", StringComparison.Ordinal))
                    throw Failure("not_openapi_document", "the document has no OpenAPI 3.x version field");
            }

            var info = root["info"] as JsonObject;
            var title = info?["title"]?.GetValue<string>();
            var apiVersion = info?["version"]?.GetValue<string>();

            var requests = new List<ApikerImportedRequest>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (root["paths"] is JsonObject paths)
            {
                foreach (var pathEntry in paths)
                {
                    if (pathEntry.Value is not JsonObject pathItem) continue;
                    foreach (var method in Methods)
                    {
                        if (pathItem[method] is not JsonObject operation) continue;
                        var operationId = operation["operationId"]?.GetValue<string>();
                        string name;
                        if (string.IsNullOrWhiteSpace(operationId))
                        {
                            // The method is a separate badge in the dashboard, so the
                            // name carries only what the operation does: its summary
                            // when the document wrote one, otherwise its path. The
                            // operation id keeps the old "METHOD /path" form so a
                            // request imported before this rule still matches on
                            // reimport and is renamed in place.
                            operationId = $"{method.ToUpperInvariant()} {pathEntry.Key}";
                            var summary = operation["summary"]?.GetValue<string>();
                            name = Unique(names, string.IsNullOrWhiteSpace(summary) ? pathEntry.Key : summary.Trim(),
                                method.ToUpperInvariant());
                        }
                        else
                        {
                            name = Unique(names, operationId, method.ToUpperInvariant());
                        }

                        var step = new ApikerHttpStep(
                            "http",
                            method.ToUpperInvariant(),
                            PathWithQuery(pathEntry.Key, pathItem, operation),
                            [],
                            ExampleBody(operation));
                        requests.Add(new ApikerImportedRequest(name, operationId, step, Folder(operation)));
                    }
                }
            }

            return new ApikerImportResult(title, apiVersion, InTagOrder(root, requests));
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not import OpenAPI document");
            throw Failure("invalid_spec", ex.Message);
        }
    }

    private static InvalidOperationException Failure(string code, string message)
        => new($"{code}: {message}");

    // A name is unique per method, not per module: GET /users and POST /users
    // may both be named "/users" because the dashboard shows the method as its
    // own badge. A same-name same-method pair gets the -2 suffix.
    private static string Unique(HashSet<string> names, string candidate, string method)
    {
        var name = candidate;
        var suffix = 2;
        while (!names.Add($"{name}\u0000{method}")) name = $"{candidate}-{suffix++}";
        return name;
    }

    // The first tag is the operation's folder; "/" in a tag nests folders.
    // An untagged operation still gets a folder, so it cannot drown the module root.
    private static string Folder(JsonObject operation)
    {
        if (operation["tags"] is not JsonArray { Count: > 0 } tags) return DefaultFolder;
        return FolderPath(tags[0]?.GetValue<string>()) ?? DefaultFolder;
    }

    /// <summary>Where operations without a usable tag are grouped, the way Swagger UIs show them.</summary>
    public const string DefaultFolder = "default";

    private static string? FolderPath(string? tag)
    {
        var parts = (tag ?? "").Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : string.Join('/', parts);
    }

    // Folders follow the document's declared tag order; everything else keeps
    // the order it appears in. OrderBy is stable.
    private static List<ApikerImportedRequest> InTagOrder(JsonObject root, List<ApikerImportedRequest> requests)
    {
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        if (root["tags"] is JsonArray declared)
        {
            foreach (var node in declared)
            {
                var folder = FolderPath((node as JsonObject)?["name"]?.GetValue<string>());
                if (folder is not null) rank.TryAdd(folder, rank.Count);
            }
        }

        return [.. requests.OrderBy(r => r.Folder is not null && rank.TryGetValue(r.Folder, out var at) ? at : int.MaxValue)];
    }

    // Path-level parameters apply to every operation under them, so they are
    // merged before the placeholders are built. OpenAPI 3.x and Swagger 2.0
    // declare query parameters the same way.
    private static string PathWithQuery(string path, JsonObject pathItem, JsonObject operation)
    {
        var query = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in new[] { pathItem["parameters"], operation["parameters"] })
        {
            if (source is not JsonArray parameters) continue;
            foreach (var node in parameters)
            {
                if (node is not JsonObject parameter) continue;
                if (!string.Equals(parameter["in"]?.GetValue<string>(), "query", StringComparison.Ordinal)) continue;
                var name = parameter["name"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name)) query.Add($"{name}={{{{{name}}}}}");
            }
        }
        return query.Count == 0 ? path : $"{path}?{string.Join('&', query)}";
    }

    private static string? ExampleBody(JsonObject operation)
    {
        if (operation["requestBody"] is JsonObject body)
        {
            if (body["content"] is not JsonObject content) return null;
            foreach (var media in content)
            {
                if (media.Value is JsonObject value && value["example"] is JsonNode example)
                    return example.ToJsonString();
            }
            return null;
        }
        // Swagger 2.0 keeps the request body in a parameter with "in": "body".
        if (operation["parameters"] is not JsonArray parameters) return null;
        foreach (var node in parameters)
        {
            if (node is not JsonObject parameter) continue;
            if (!string.Equals(parameter["in"]?.GetValue<string>(), "body", StringComparison.Ordinal)) continue;
            if (parameter["x-example"] is JsonNode xExample)
                return xExample is JsonValue value && value.TryGetValue<string>(out var text)
                    ? text
                    : xExample.ToJsonString();
            if (parameter["schema"] is JsonObject schema && schema["example"] is JsonNode example)
                return example.ToJsonString();
            return null;
        }
        return null;
    }
}
