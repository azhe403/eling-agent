using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// A stub of the provider routes that follows the contract of the 2026-12-25 design:
/// one ordered list, a per-row status, the Claude Code switch and a selection per chat.
/// </summary>
internal sealed class ProviderTestBackend : HttpMessageHandler
{
    private readonly object _gate = new();
    private int _nextId = 1;

    public List<JsonObject> Profiles { get; } = [];
    public Dictionary<string, string> Statuses { get; } = [];
    public Dictionary<string, JsonObject> Selections { get; } = [];
    public bool IsClaudeCodeEnabled { get; set; }

    /// <summary>The state of the installation; null is a backend that does not have the route.</summary>
    public string? InstallState { get; set; } = """{"state":"idle","message":"","output":""}""";
    public string LogFormat { get; set; } = "text";

    /// <summary>"METHOD path body" of every request, in order.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Answers a request instead of the stub, or returns null to let the stub answer.</summary>
    public Func<string, string, HttpResponseMessage?>? Override { get; set; }

    /// <summary>Holds back the answer to a request ("METHOD path") until the task completes.</summary>
    public Func<string, Task>? Delay { get; set; }

    public JsonObject Add(string id, string name, string kind = "api", bool enabled = true, string? model = null)
    {
        var profile = new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["kind"] = kind,
            ["enabled"] = enabled,
            ["baseUrl"] = kind == "api" ? "http://127.0.0.1:11434/v1" : null,
            ["model"] = model,
            ["hasKey"] = false,
            ["programPath"] = null,
            ["modelsCached"] = new JsonArray()
        };
        Profiles.Add(profile);
        return profile;
    }

    public ElingApiClient CreateApi(ILogger<ElingApiClient>? logger = null) =>
        new(() => "http://127.0.0.1:1", logger ?? NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };

    public int Count(string prefix) => Requests.Count(request => request.StartsWith(prefix, StringComparison.Ordinal));

    public static HttpResponseMessage Failure(HttpStatusCode status, string message) => new(status)
    {
        Content = new StringContent(
            new JsonObject { ["code"] = "error", ["message"] = message, ["data"] = null }.ToJsonString(),
            Encoding.UTF8,
            "application/json")
    };

    public static HttpResponseMessage Ok(JsonNode? data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = data?.DeepClone() }.ToJsonString(),
            Encoding.UTF8,
            "application/json")
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var call = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        Requests.Enqueue($"{call} {body}".TrimEnd());
        HttpResponseMessage answer;
        lock (_gate)
        {
            answer = Override?.Invoke(call, body) ?? Answer(request.Method.Method, request.RequestUri.AbsolutePath, body);
        }

        if (Delay?.Invoke(call) is { } wait) await wait.WaitAsync(cancellationToken);
        return answer;
    }

    private HttpResponseMessage Answer(string method, string path, string body)
    {
        const string root = "/api/agent/provider";
        if (path == "/api/logs/config")
        {
            if (method == "PUT") LogFormat = Parse(body)["format"]!.GetValue<string>();
            return Ok(new JsonObject { ["format"] = LogFormat });
        }

        if (path.StartsWith("/api/agent/chats/", StringComparison.Ordinal) && path.EndsWith("/selection", StringComparison.Ordinal))
        {
            return AnswerSelection(method, path.Split('/')[4], body);
        }

        if (path == $"{root}/settings")
        {
            if (method == "PUT") IsClaudeCodeEnabled = Parse(body)["claudeCodeEnabled"]!.GetValue<bool>();
            return Ok(new JsonObject { ["claudeCodeEnabled"] = IsClaudeCodeEnabled });
        }

        if (path == $"{root}/claude-code/install" && InstallState is { } install)
        {
            if (method == "POST") InstallState = install = """{"state":"running","message":"","output":""}""";
            var answer = Ok(JsonNode.Parse(install));
            if (method == "POST") answer.StatusCode = HttpStatusCode.Accepted;
            return answer;
        }

        if (path == $"{root}/profiles") return method == "POST" ? Create(Parse(body)) : Ok(List());
        if (path == $"{root}/profiles/order") return Reorder(Parse(body));
        if (!path.StartsWith($"{root}/profiles/", StringComparison.Ordinal)) return Failure(HttpStatusCode.NotFound, "Not found");

        var parts = path[$"{root}/profiles/".Length..].Split('/');
        if (Profiles.FirstOrDefault(candidate => Id(candidate) == parts[0]) is not { } profile)
        {
            return Failure(HttpStatusCode.NotFound, "Unknown provider");
        }

        switch (parts.Length == 1 ? method : parts[1])
        {
            case "DELETE":
                Profiles.Remove(profile);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case "PUT":
                Update(profile, Parse(body));
                return Ok(View(profile));
            case "models":
                profile["modelsCached"] = new JsonArray("m1", "m2");
                return Ok(new JsonObject { ["models"] = new JsonArray("m1", "m2") });
            case "test":
                return Ok(new JsonObject { ["ok"] = true, ["message"] = "Answered in 120 ms" });
            default:
                return Ok(JsonNode.Parse(Statuses.GetValueOrDefault(parts[0], """{"state":"ok","message":"Ready"}""")));
        }
    }

    private HttpResponseMessage AnswerSelection(string method, string chatId, string body)
    {
        if (!Selections.TryGetValue(chatId, out var selection)) return Failure(HttpStatusCode.NotFound, "Unknown chat");
        if (method == "PUT")
        {
            var next = Parse(body);
            var id = next["providerId"]?.GetValue<string>();
            var kind = Profiles.First(profile => Id(profile) == id)["kind"]!.GetValue<string>();
            if (selection["locked"]!.GetValue<bool>() && selection["kind"]?.GetValue<string>() != kind)
            {
                return Failure(HttpStatusCode.Conflict, "The kind of this chat is fixed");
            }

            selection["providerId"] = id;
            selection["model"] = next["model"]?.DeepClone();
            selection["kind"] = kind;
            selection["missing"] = false;
        }

        return Ok(selection);
    }

    private HttpResponseMessage Create(JsonObject body)
    {
        var name = body["name"]!.GetValue<string>();
        if (Profiles.Any(profile => string.Equals(profile["name"]!.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase)))
        {
            return Failure(HttpStatusCode.BadRequest, "A provider with this name already exists.");
        }

        var created = Add($"new{_nextId++}", name, body["kind"]!.GetValue<string>());
        Update(created, body);
        return Ok(View(created));
    }

    private HttpResponseMessage Reorder(JsonObject body)
    {
        var ids = body["ids"]!.AsArray().Select(id => id!.GetValue<string>()).ToList();
        if (!ids.Order().SequenceEqual(Profiles.Select(Id).Order()))
        {
            return Failure(HttpStatusCode.Conflict, "The list changed");
        }

        var sorted = ids.Select(id => Profiles.First(profile => Id(profile) == id)).ToList();
        Profiles.Clear();
        Profiles.AddRange(sorted);
        return Ok(List());
    }

    private static void Update(JsonObject profile, JsonObject body)
    {
        // A key is only kept for the server it was entered for.
        if (body["baseUrl"]?.GetValue<string>() is { Length: > 0 } next && profile["baseUrl"]?.GetValue<string>() is { } current
            && new Uri(next).GetLeftPart(UriPartial.Authority) != new Uri(current).GetLeftPart(UriPartial.Authority))
        {
            profile["hasKey"] = false;
        }

        foreach (var field in new[] { "name", "baseUrl", "model", "programPath", "enabled" })
        {
            if (body[field] is not { } value) continue;
            profile[field] = value.GetValueKind() == JsonValueKind.String && value.GetValue<string>().Length == 0 ? null : value.DeepClone();
        }

        if (body["apiKey"]?.GetValue<string>() is { Length: > 0 }) profile["hasKey"] = true;
    }

    private JsonArray List() => new([.. Profiles.Select(profile => (JsonNode)View(profile))]);

    private JsonObject View(JsonObject profile)
    {
        var view = profile.DeepClone().AsObject();
        view["isDefault"] = ReferenceEquals(profile, Profiles.FirstOrDefault(candidate =>
            candidate["enabled"]!.GetValue<bool>() && (candidate["kind"]!.GetValue<string>() == "api" || IsClaudeCodeEnabled)));
        return view;
    }

    private static string Id(JsonObject profile) => profile["id"]!.GetValue<string>();

    private static JsonObject Parse(string body) => JsonNode.Parse(body)!.AsObject();
}
