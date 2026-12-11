using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Apiker;

/// <summary>
/// Turns a Postman Collection v2.x JSON document into request drafts. It
/// parses and projects only: no script runs and nothing is fetched.
/// </summary>
public static class ApikerPostmanImporter
{
    private const int MaxSpecBytes = 4 * 1024 * 1024;

    /// <summary>Imports a Postman collection into named request drafts.</summary>
    public static ApikerImportResult Import(string json, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (Encoding.UTF8.GetByteCount(json) > MaxSpecBytes)
                throw Failure("spec_too_large", "the collection exceeds the 4 MB cap");

            var root = JsonNode.Parse(json) as JsonObject
                ?? throw Failure("invalid_spec", "the collection is not a JSON object");
            var info = root["info"] as JsonObject;
            if (root["item"] is not JsonArray items)
                throw Failure("invalid_spec", "the collection has no items");

            var requests = new List<ApikerImportedRequest>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var operationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(items, "", requests, names, operationIds);
            return new ApikerImportResult(Text(info, "name"), null, requests);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not import Postman collection");
            throw Failure("invalid_spec", ex.Message);
        }
    }

    // A folder is any item with nested items; a leaf is one draft. The folder
    // path is the chain of folder names. Display names and operation ids are
    // made unique separately: an operation id comes from the original name, so
    // adding items elsewhere never renames an existing request on reimport.
    private static void Collect(
        JsonArray items,
        string folder,
        List<ApikerImportedRequest> requests,
        HashSet<string> names,
        HashSet<string> operationIds)
    {
        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            var itemName = Text(item, "name")?.Trim();
            if (item["item"] is JsonArray children)
            {
                var nested = string.IsNullOrWhiteSpace(itemName) ? folder : Combine(folder, itemName);
                Collect(children, nested, requests, names, operationIds);
                continue;
            }
            if (item["request"] is not JsonObject request) continue;
            var original = string.IsNullOrWhiteSpace(itemName) ? "request" : itemName;
            requests.Add(new ApikerImportedRequest(
                Unique(names, original),
                Unique(operationIds, Combine(folder, original)),
                new ApikerHttpStep("http", Method(request), Url(request["url"]), Headers(request), Body(request)),
                folder.Length == 0 ? null : folder));
        }
    }

    private static string Combine(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    private static string Method(JsonObject request)
    {
        var method = Text(request, "method");
        return string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
    }

    // Only the path is stored, like an OpenAPI import: the step keeps the
    // relative path (plus query) and a run completes it with the chosen
    // environment's base URL. The scheme and authority are Postman's target,
    // not the request's identity, and a leading {{variable}} segment such as
    // {{baseUrl}} is that same base in disguise, so both are dropped. Later
    // variables stay: they are the placeholders the panel fills in.
    private static string Url(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var raw)) return PathOnly(raw);
        if (node is not JsonObject url) return "";
        // A raw URL is authoritative; the pieces are only assembled when it is absent.
        if (Text(url, "raw") is { Length: > 0 } given) return PathOnly(given);

        var path = Parts(url["path"], "/");
        var query = QueryPairs(url["query"]);
        var relative = path.Length > 0 ? "/" + path : "/";
        if (query.Length > 0) relative += "?" + query;
        return PathOnly(relative);
    }

    private static string PathOnly(string url)
    {
        var text = url.Trim();
        // Drop scheme and authority ("https://host:port") when present.
        var schemeAt = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeAt >= 0) text = AfterAuthority(text, schemeAt + 3);
        else if (text.StartsWith("//", StringComparison.Ordinal)) text = AfterAuthority(text, 2);

        // The query (and fragment) ride along untouched; only the head drops
        // leading variable segments.
        var tailAt = text.IndexOfAny(['?', '#']);
        var head = tailAt < 0 ? text : text[..tailAt];
        var tail = tailAt < 0 ? "" : text[tailAt..];

        var rest = head.TrimStart('/');
        while (rest.Length > 0)
        {
            var slash = rest.IndexOf('/');
            var segment = slash < 0 ? rest : rest[..slash];
            if (!IsPureVariable(segment)) break;
            rest = slash < 0 ? "" : rest[(slash + 1)..].TrimStart('/');
        }
        return "/" + rest + tail;
    }

    private static string AfterAuthority(string text, int from)
    {
        var slash = text.IndexOf('/', from);
        var query = text.IndexOf('?', from);
        if (slash >= 0 && (query < 0 || slash < query)) return text[slash..];
        return query >= 0 ? "/" + text[query..] : "/";
    }

    private static bool IsPureVariable(string segment)
    {
        var trimmed = segment.Trim();
        if (trimmed.Length <= 4
            || !trimmed.StartsWith("{{", StringComparison.Ordinal)
            || !trimmed.EndsWith("}}", StringComparison.Ordinal)) return false;
        var inner = trimmed[2..^2];
        return inner.Trim().Length > 0 && !inner.Contains('{') && !inner.Contains('}');
    }

    // Postman stores url parts as either one string or an array of segments.
    private static string Parts(JsonNode? node, string separator)
    {
        if (node is JsonArray array)
            return string.Join(separator, array
                .Select((part) => part is JsonValue value && value.TryGetValue<string>(out var text) ? text : "")
                .Where((part) => part.Length > 0));
        return node is JsonValue single && single.TryGetValue<string>(out var one) ? one : "";
    }

    private static string QueryPairs(JsonNode? node)
    {
        if (node is not JsonArray entries) return "";
        var pairs = new List<string>();
        foreach (var entry in entries)
        {
            if (entry is not JsonObject pair || IsDisabled(pair)) continue;
            var key = Text(pair, "key");
            if (string.IsNullOrWhiteSpace(key)) continue;
            pairs.Add($"{key}={Text(pair, "value")}");
        }
        return string.Join('&', pairs);
    }

    private static IReadOnlyList<ApikerHeader> Headers(JsonObject request)
    {
        var headers = new List<ApikerHeader>();
        if (request["header"] is not JsonArray entries) return headers;
        foreach (var entry in entries)
        {
            if (entry is not JsonObject header || IsDisabled(header)) continue;
            var key = Text(header, "key");
            if (string.IsNullOrWhiteSpace(key)) continue;
            headers.Add(new ApikerHeader(key, Text(header, "value") ?? ""));
        }
        return headers;
    }

    private static string? Body(JsonObject request)
    {
        if (request["body"] is not JsonObject body) return null;
        return Text(body, "mode") switch
        {
            "raw" => Text(body, "raw") is { Length: > 0 } raw ? raw : null,
            "urlencoded" => FormPairs(body["urlencoded"]),
            // formdata, file and graphql have no faithful HTTP-body equivalent here.
            _ => null,
        };
    }

    private static string? FormPairs(JsonNode? node)
    {
        if (node is not JsonArray entries) return null;
        var pairs = new List<string>();
        foreach (var entry in entries)
        {
            if (entry is not JsonObject pair || IsDisabled(pair)) continue;
            var key = Text(pair, "key");
            if (string.IsNullOrWhiteSpace(key)) continue;
            pairs.Add($"{key}={Text(pair, "value")}");
        }
        return pairs.Count == 0 ? null : string.Join('&', pairs);
    }

    private static bool IsDisabled(JsonObject entry)
        => entry["disabled"] is JsonValue value && value.TryGetValue<bool>(out var disabled) && disabled;

    private static string? Text(JsonObject? node, string property)
        => node?[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static InvalidOperationException Failure(string code, string message)
        => new($"{code}: {message}");

    private static string Unique(HashSet<string> names, string candidate)
    {
        var name = candidate;
        var suffix = 2;
        while (!names.Add(name)) name = $"{candidate}-{suffix++}";
        return name;
    }
}
