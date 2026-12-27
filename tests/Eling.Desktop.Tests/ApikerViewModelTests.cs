using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Apiker page: the module tree (description in parentheses), the module
/// detail, and the General / Headers / Environments forms whose Cancel
/// returns the draft to the stored values.
/// </summary>
public class ApikerViewModelTests
{
    private sealed record HeaderState(
        string Name,
        string Value,
        bool Enabled);

    private sealed record RequestState(
        string Id,
        string Name,
        string Source,
        string Method,
        string PathOrUrl,
        string? Folder,
        string? Body = null);

    private sealed record EnvState(
        string Id,
        string Name,
        string BaseUrl,
        bool IsDefault,
        bool BlocksMutations = false);

    private sealed record PresetState(
        string Id,
        string RequestId,
        string Name,
        string Inputs,
        int Version = 0)
    {
        public DateTimeOffset UpdatedAt => new DateTimeOffset(2026, 12, 16, 5, 0, 0, TimeSpan.Zero).AddMinutes(Version);
    }

    private sealed class SourceState(
        string id,
        string kind,
        string? url,
        string? title,
        string? nameOverride,
        bool scheduleEnabled,
        int? intervalMinutes)
    {
        public string Id { get; } = id;
        public string Kind { get; } = kind;
        public string Url { get; set; } = url ?? "";
        public string? Title { get; } = title;
        public string? NameOverride { get; set; } = nameOverride;
        public bool ScheduleEnabled { get; set; } = scheduleEnabled;
        public int? IntervalMinutes { get; set; } = intervalMinutes;
        public string? FileName { get; set; } = kind == "file" ? "openapi.json" : null;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public string ModuleName { get; set; } = "Orders";
        public string? ModuleDescription { get; set; } = "Order APIs";
        public List<HeaderState> Headers { get; private set; } = [new("X-Trace", "1", true)];
        public List<EnvState> Environments { get; private set; } = [new("e1", "Dev", "http://localhost:5000", true)];

        public List<SourceState> Sources { get; } =
        [
            new("s1", "url", "https://example.com/orders.json", "Orders API", "Orders Prod", true, 120),
            new("s2", "url", "https://example.com/legacy.json", "Legacy", null, false, 30),
            new("s3", "file", null, "Uploaded", null, false, null)
        ];

        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        /// <summary>When set, /run answers with this object instead of the text pong.</summary>
        public object? RunResponse { get; set; }

        /// <summary>When set, /run waits for it.</summary>
        public TaskCompletionSource? RunGate { get; set; }

        /// <summary>Gives the child module m2 one request.</summary>
        public bool ChildRequest { get; set; }

        public List<PresetState> Presets { get; } =
        [
            new("preset-1", "r1", "Big page",
                "{\"body\":\"from preset\",\"query\":{\"page\":\"5\"}}")
        ];

        public List<RequestState> StoredRequests { get; } =
        [
            new("r1", "list orders", "openapi", "GET", "/orders", null),
            new("r2", "hand written", "manual", "POST", "/manual", "a/b")
        ];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests)
            {
                Requests.Add($"{request.Method} {path}");
            }

            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (body is not null)
            {
                lock (Bodies)
                {
                    Bodies.Add(body);
                }
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/api/apiker/tree", StringComparison.Ordinal))
            {
                return Json(Envelope(TreeJson()));
            }

            if (ChildRequest && request.Method == HttpMethod.Get && path.EndsWith("/modules/m2", StringComparison.Ordinal))
            {
                return Json(Envelope("""{"module":{"id":"m2","name":"Admin"},"requests":[{"id":"r9","moduleId":"m2","name":"Users","source":"manual","steps":[{"kind":"http","method":"GET","pathOrUrl":"/users"}]}]}"""));
            }

            if (RunGate is not null && path.EndsWith("/apiker/run", StringComparison.Ordinal)) await RunGate.Task;

            if (request.Method == HttpMethod.Get && path.Contains("/modules/", StringComparison.Ordinal))
            {
                return Json(Envelope(path.EndsWith("/m1", StringComparison.Ordinal) ? DetailJson() : EmptyDetailJson(path.Split('/')[^1])));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/spec-sources/resolve", StringComparison.Ordinal))
            {
                return Json(Envelope("{}"));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/requests", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                var created = new RequestState(
                    "req-new",
                    root.GetProperty("name").ValueKind == JsonValueKind.String
                        ? root.GetProperty("name").GetString()!
                        : "new",
                    "manual",
                    root.GetProperty("method").GetString()!,
                    root.GetProperty("pathOrUrl").GetString()!,
                    root.GetProperty("folder").ValueKind == JsonValueKind.String
                        ? root.GetProperty("folder").GetString()
                        : null);
                StoredRequests.Add(created);
                return Json(Envelope(JsonSerializer.Serialize(RequestJson(created))));
            }

            if (request.Method == HttpMethod.Put && path.EndsWith("/file", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^2];
                var source = Sources.Single(candidate => candidate.Id == id);
                source.FileName = "reimported.json";
                return Json(Envelope(JsonSerializer.Serialize(SourceJson(source))));
            }

            if (request.Method == HttpMethod.Delete && path.Contains("/spec-sources/", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^1];
                Sources.RemoveAll(source => source.Id == id);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Put && path.Contains("/spec-sources/", StringComparison.Ordinal))
            {
                var segments = path.Split('/');
                var id = segments[^2];
                var source = Sources.Single(candidate => candidate.Id == id);
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                if (path.EndsWith("/url", StringComparison.Ordinal))
                {
                    source.Url = root.GetProperty("url").GetString() ?? "";
                    return Json(Envelope(JsonSerializer.Serialize(SourceJson(source))));
                }

                if (path.EndsWith("/name", StringComparison.Ordinal))
                {
                    source.NameOverride = root.GetProperty("name").ValueKind == JsonValueKind.String
                        ? root.GetProperty("name").GetString()
                        : null;
                    return Json(Envelope(JsonSerializer.Serialize(SourceJson(source))));
                }
            }

            if (request.Method == HttpMethod.Put && path.EndsWith("/schedule", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                var enabled = root.GetProperty("enabled").GetBoolean();
                var interval = root.GetProperty("intervalMinutes").GetInt32();
                foreach (var source in Sources.Where(source => source.Kind == "url"))
                {
                    source.ScheduleEnabled = enabled;
                    source.IntervalMinutes = interval;
                }

                return Json(Envelope(JsonSerializer.Serialize(Sources.Select(SourceJson))));
            }

            if (request.Method == HttpMethod.Put && path.EndsWith("/environments", StringComparison.Ordinal))
            {                using var document = JsonDocument.Parse(body!);
                Environments = document.RootElement.GetProperty("environments").EnumerateArray()
                    .Select(element => new EnvState(
                        element.GetProperty("id").GetString() ?? "",
                        element.GetProperty("name").GetString() ?? "",
                        element.GetProperty("baseUrl").GetString() ?? "",
                        element.GetProperty("isDefault").GetBoolean(),
                        element.TryGetProperty("blocksMutations", out var guard) && guard.GetBoolean()))
                    .ToList();
                return Json(Envelope(JsonSerializer.Serialize(Environments.Select(EnvJson))));
            }

            if (request.Method == HttpMethod.Put && path.Contains("/requests/", StringComparison.Ordinal)
                && path.EndsWith("/path", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                var id = path.Split('/')[^2];
                var index = StoredRequests.FindIndex(candidate => candidate.Id == id);
                var stored = StoredRequests[index];
                var updated = stored with
                {
                    Method = root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String
                        ? method.GetString()!
                        : stored.Method,
                    PathOrUrl = root.GetProperty("pathOrUrl").GetString() ?? stored.PathOrUrl,
                };
                StoredRequests[index] = updated;
                return Json(Envelope(JsonSerializer.Serialize(RequestJson(updated))));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/run", StringComparison.Ordinal))
            {
                return Json(Envelope(JsonSerializer.Serialize(RunResponse ?? new
                {
                    ok = true,
                    statusCode = 200,
                    reasonPhrase = "OK",
                    headers = new Dictionary<string, string> { ["content-type"] = "application/json" },
                    body = "{\"pong\":true}",
                    isBinary = false,
                    bodyTruncated = false,
                    durationMs = 12,
                    timedOut = false,
                    error = (string?)null,
                    code = (string?)null
                })));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/presets", StringComparison.Ordinal))
            {
                var requestId = request.RequestUri!.Query.TrimStart('?').Split('&')
                    .Select(part => part.Split('=', 2))
                    .Where(pair => pair[0] == "requestId")
                    .Select(pair => Uri.UnescapeDataString(pair[1]))
                    .FirstOrDefault();
                return Json(Envelope(JsonSerializer.Serialize(
                    Presets.Where(preset => preset.RequestId == requestId).Select(PresetJson))));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/presets", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                var created = new PresetState(
                    "preset-new",
                    root.GetProperty("requestId").GetString()!,
                    root.GetProperty("name").GetString()!,
                    root.GetProperty("inputs").GetString()!);
                Presets.Add(created);
                return Json(Envelope(JsonSerializer.Serialize(PresetJson(created))));
            }

            if (request.Method == HttpMethod.Post && path.Contains("/presets/", StringComparison.Ordinal)
                && path.EndsWith("/duplicate", StringComparison.Ordinal))
            {
                var source = Presets.Single(preset => preset.Id == path.Split('/')[^2]);
                using var document = JsonDocument.Parse(body!);
                var name = document.RootElement.GetProperty("name").GetString();
                var copy = source with
                {
                    Id = "preset-copy",
                    Name = string.IsNullOrWhiteSpace(name) ? $"{source.Name} (copy)" : name!,
                };
                Presets.Add(copy);
                return Json(Envelope(JsonSerializer.Serialize(PresetJson(copy))));
            }

            if (request.Method == HttpMethod.Put && path.Contains("/presets/", StringComparison.Ordinal))
            {
                var index = Presets.FindIndex(preset => preset.Id == path.Split('/')[^1]);
                var stored = Presets[index];
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                var name = root.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String
                    ? named.GetString()
                    : null;
                var inputs = root.TryGetProperty("inputs", out var saved) && saved.ValueKind == JsonValueKind.String
                    ? saved.GetString()
                    : null;
                if (root.TryGetProperty("expectedUpdatedAt", out var expected)
                    && expected.ValueKind == JsonValueKind.String
                    && expected.GetDateTimeOffset() != stored.UpdatedAt)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }

                var updated = stored with
                {
                    Name = name ?? stored.Name,
                    Inputs = inputs ?? stored.Inputs,
                    Version = stored.Version + 1
                };
                Presets[index] = updated;
                return Json(Envelope(JsonSerializer.Serialize(PresetJson(updated))));
            }

            if (request.Method == HttpMethod.Delete && path.Contains("/presets/", StringComparison.Ordinal))
            {
                Presets.RemoveAll(preset => preset.Id == path.Split('/')[^1]);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Put && path.Contains("/modules/", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body!);
                var root = document.RootElement;
                if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                {
                    ModuleName = name.GetString()!;
                }

                if (root.TryGetProperty("description", out var description))
                {
                    ModuleDescription = description.ValueKind == JsonValueKind.String ? description.GetString() : null;
                }

                if (root.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Array)
                {
                    Headers = headers.EnumerateArray()
                        .Select(element => new HeaderState(
                            element.GetProperty("name").GetString() ?? "",
                            element.GetProperty("value").GetString() ?? "",
                            element.GetProperty("enabled").GetBoolean()))
                        .ToList();
                }

                return Json(Envelope(JsonSerializer.Serialize(ModuleJson())));
            }

            return Json(Envelope("{}"));
        }

        private static object EnvJson(EnvState environment) => new
        {
            id = environment.Id,
            moduleId = "m1",
            name = environment.Name,
            baseUrl = environment.BaseUrl,
            headers = Array.Empty<object>(),
            isDefault = environment.IsDefault,
            blocksMutations = environment.BlocksMutations,
            createdAt = "2026-12-16T05:00:00Z",
            updatedAt = "2026-12-16T05:00:00Z"
        };

        private static object RequestJson(RequestState request) => new
        {
            id = request.Id,
            moduleId = "m1",
            name = request.Name,
            source = request.Source,
            folder = request.Folder,
            steps = new[]
            {
                new
                {
                    kind = "http",
                    method = request.Method,
                    pathOrUrl = request.PathOrUrl,
                    headers = Array.Empty<object>(),
                    body = request.Body
                }
            }
        };

        private static object SourceJson(SourceState source) => new
        {
            id = source.Id,
            moduleId = "m1",
            kind = source.Kind,
            url = source.Kind == "url" ? source.Url : null,
            originalFileName = source.FileName,
            payloadFile = "payload.json",
            title = source.Title,
            version = (string?)null,
            operationCount = 3,
            scheduleEnabled = source.ScheduleEnabled,
            intervalMinutes = source.IntervalMinutes,
            nextRunAt = (string?)null,
            lastRunAt = (string?)null,
            lastStatus = "ok",
            lastError = (string?)null,
            importedAt = "2026-12-16T05:00:00Z",
            updatedAt = "2026-12-16T05:00:00Z",
            consecutiveFailures = 0,
            sortOrder = 0,
            nameOverride = source.NameOverride
        };

        private static object PresetJson(PresetState preset) => new
        {
            id = preset.Id,
            requestId = preset.RequestId,
            name = preset.Name,
            inputs = preset.Inputs,
            createdAt = "2026-12-16T05:00:00Z",
            updatedAt = preset.UpdatedAt
        };

        private object ModuleJson() => new
        {
            id = "m1",
            name = ModuleName,
            parentId = (string?)null,
            description = ModuleDescription,
            sortOrder = 0,
            createdAt = "2026-12-16T05:00:00Z",
            updatedAt = "2026-12-16T05:00:00Z",
            headers = Headers.Select(header => new { name = header.Name, value = header.Value, enabled = header.Enabled })
        };

        /// <summary>Only the first module has requests.</summary>
        private static string EmptyDetailJson(string id) => JsonSerializer.Serialize(new
        {
            module = new { id, name = id, headers = Array.Empty<object>() },
            requests = Array.Empty<object>(),
            environments = Array.Empty<object>(),
            specSources = Array.Empty<object>()
        });

        private string DetailJson() => JsonSerializer.Serialize(new
        {
            module = ModuleJson(),
            requests = StoredRequests.Select(RequestJson),
            environments = Environments.Select(EnvJson),
            specSources = Sources.Select(SourceJson)
        });

        private string TreeJson()
        {
            var root = new
            {
                id = "m1",
                name = ModuleName,
                parentId = (string?)null,
                description = ModuleDescription,
                children = new object[]
                {
                    new { id = "m2", name = "Admin", parentId = "m1", description = "", children = Array.Empty<object>() },
                    new
                    {
                        id = "m4", name = "Deep", parentId = "m1", description = (string?)null,
                        children = new object[]
                        {
                            new { id = "m5", name = "Leaf", parentId = "m4", description = "leaf ops", children = Array.Empty<object>() }
                        }
                    }
                }
            };
            var other = new { id = "m3", name = "Root", parentId = (string?)null, description = (string?)null, children = Array.Empty<object>() };
            return JsonSerializer.Serialize(new object[] { root, other });
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private static (ApikerViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new ApikerViewModel(api, NullLogger<ApikerViewModel>.Instance), handler);
    }

    private static async Task<(ApikerViewModel Vm, StubHandler Handler)> CreateLoadedAsync()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedModule = vm.ModuleRows.Single(row => row.Id == "m1");
        await vm.PendingDetailLoad!;
        return (vm, handler);
    }

    [Fact]
    public async Task LoadAsync_FlattensDepthFirst_AndPutsTheDescriptionInTheLabel()
    {
        var (vm, handler) = Create();

        await vm.LoadAsync();

        Assert.Contains("GET /api/apiker/tree", handler.Requests);
        var modules = vm.ModuleRows.Where(row => row.IsModule).ToList();
        Assert.Equal(["m1", "m2", "m4", "m5", "m3"], modules.Select(row => row.Id));
        Assert.Equal("Orders (Order APIs)", modules[0].Label);
        Assert.Equal("Admin", modules[1].Label);
        Assert.Equal("Leaf (leaf ops)", modules[3].Label);
        Assert.Equal("Root", modules[4].Label);
        Assert.Equal([0, 1, 1, 2, 0], modules.Select(row => row.Depth));
    }

    [Fact]
    public async Task LoadAsync_KeepsTheSelectedModuleById()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();
        vm.SelectedModule = vm.ModuleRows.Single(row => row.Id == "m5");

        await vm.LoadAsync();

        Assert.Equal("m5", vm.SelectedModule!.Id);
        Assert.Equal("Leaf (leaf ops)", vm.SelectedTitle);
    }

    [Fact]
    public async Task SelectingAModule_NestsItsRequestsUnderItsTreeRow()
    {
        var (vm, _) = await CreateLoadedAsync();

        var ids = vm.ModuleRows.Select(row => row.Id).ToList();
        var module = ids.IndexOf("m1");
        Assert.Equal(["m1:a", "r1"], ids.Skip(module + 1).Take(2));
        var requestRow = vm.ModuleRows[module + 2];
        Assert.True(requestRow.IsRequest);
        Assert.Equal("GET", requestRow.Method);
        Assert.Equal(vm.ModuleRows[module].Depth + 1, requestRow.Depth);
    }

    [Fact]
    public async Task SelectingARequestInTheTree_OpensItsEditor_AndKeepsTheModuleSelected()
    {
        var (vm, _) = await CreateLoadedAsync();
        var requestRow = vm.ModuleRows.Single(row => row.Request?.Id == "r1");

        vm.SelectedTreeRow = requestRow;

        Assert.Same(vm.RequestRows.Single(row => row.Id == "r1"), vm.SelectedRequest);
        Assert.True(vm.HasSelectedRequest);
        Assert.Equal("m1", vm.SelectedModule!.Id);
        Assert.Equal("/orders", vm.RequestPathDraft);
    }

    [Fact]
    public async Task CollapsingAModule_HidesItsRequests_AndExpandingBringsThemBack()
    {
        var (vm, _) = await CreateLoadedAsync();
        var moduleRow = vm.ModuleRows.Single(row => !row.IsRequest && row.Id == "m1");
        Assert.True(moduleRow.CanExpand);

        await vm.ToggleModuleCommand.Execute(moduleRow).FirstAsync().ToTask();

        Assert.DoesNotContain(vm.ModuleRows, row => row.IsRequest);
        Assert.False(vm.ModuleRows.Single(row => !row.IsRequest && row.Id == "m1").IsExpanded);

        await vm.ToggleModuleCommand
            .Execute(vm.ModuleRows.Single(row => !row.IsRequest && row.Id == "m1"))
            .FirstAsync().ToTask();

        Assert.Contains(vm.ModuleRows, row => row.Request?.Id == "r1");
        Assert.True(vm.ModuleRows.Single(row => !row.IsRequest && row.Id == "m1").IsExpanded);
    }

    [Fact]
    public async Task SelectingAModule_FillsEveryFormDraft_AndOffersNoParentFromItsOwnSubtree()
    {
        var (vm, _) = await CreateLoadedAsync();

        Assert.Equal("Orders", vm.GeneralName);
        Assert.Equal("Order APIs", vm.GeneralDescription);
        Assert.Equal([null, "m3"], vm.ParentOptions.Select(option => option.Id));
        Assert.Equal("Root", vm.GeneralParent!.Label);
        Assert.Equal("X-Trace", Assert.Single(vm.HeaderDrafts).Name);
        Assert.Equal("Dev", Assert.Single(vm.EnvironmentDrafts).Name);
    }

    [Fact]
    public async Task CancelGeneral_RestoresTheStoredModule()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.GeneralName = "Edited";
        vm.GeneralDescription = "Edited description";

        await vm.CancelGeneralCommand.Execute().FirstAsync().ToTask();

        Assert.Equal("Orders", vm.GeneralName);
        Assert.Equal("Order APIs", vm.GeneralDescription);
        Assert.DoesNotContain(handler.Requests, request => request.StartsWith("PUT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaveGeneral_PutsTheModule()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.GeneralName = "Renamed";

        await vm.SaveGeneralCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("PUT /api/apiker/modules/m1", handler.Requests);
        Assert.Contains(handler.Bodies, body => body.Contains("\"name\":\"Renamed\"", StringComparison.Ordinal));
        Assert.Equal("Renamed", vm.ModuleRows.Single(row => row.Id == "m1").Name);
    }

    [Fact]
    public async Task CancelHeaders_RestoresTheStoredHeaderList()
    {
        var (vm, _) = await CreateLoadedAsync();
        vm.HeaderDrafts.Add(new ApikerHeaderDraft(new ApikerHeaderDto { Name = "Extra", Value = "x" }));
        vm.HeaderDrafts[0].Value = "changed";

        await vm.CancelHeadersCommand.Execute().FirstAsync().ToTask();

        var header = Assert.Single(vm.HeaderDrafts);
        Assert.Equal("X-Trace", header.Name);
        Assert.Equal("1", header.Value);
    }

    [Fact]
    public async Task SaveHeaders_PutsTheDraftList()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.HeaderDrafts.Add(new ApikerHeaderDraft(new ApikerHeaderDto { Name = "X-New", Value = "2" }));

        await vm.SaveHeadersCommand.Execute().FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body => body.Contains("\"name\":\"X-New\"", StringComparison.Ordinal));
        Assert.Equal(2, vm.HeaderDrafts.Count);
    }

    [Fact]
    public async Task CancelEnvironments_RestoresTheServerList()
    {
        var (vm, _) = await CreateLoadedAsync();
        vm.EnvironmentDrafts[0].Name = "Edited";
        vm.EnvironmentDrafts.Add(new ApikerEnvironmentDraft(null, "m1"));

        await vm.CancelEnvironmentsCommand.Execute().FirstAsync().ToTask();

        var environment = Assert.Single(vm.EnvironmentDrafts);
        Assert.Equal("Dev", environment.Name);
    }

    [Fact]
    public async Task SaveEnvironments_PutsTheWholeList_WithAtMostOneDefault()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.EnvironmentDrafts.Add(new ApikerEnvironmentDraft(null, "m1"));
        vm.EnvironmentDrafts[0].IsDefault = true;
        vm.EnvironmentDrafts[1].Name = "Prod";
        vm.EnvironmentDrafts[1].BaseUrl = "https://api.example.com";
        vm.EnvironmentDrafts[1].IsDefault = true;

        await vm.SaveEnvironmentsCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("PUT /api/apiker/modules/m1/environments", handler.Requests);
        Assert.Single(handler.Environments, environment => environment.IsDefault);
        Assert.Equal("Prod", handler.Environments[1].Name);
    }

    [Fact]
    public async Task TheSharedScheduleDraftReadsTheSourceChain()
    {
        var (vm, _) = await CreateLoadedAsync();

        Assert.True(vm.HasUrlSources);
        Assert.True(vm.HasSources);
        Assert.Equal(3, vm.SourceRows.Count);
        Assert.True(vm.ScheduleEnabled);
        Assert.Equal("120", vm.ScheduleInterval);
        Assert.False(vm.ScheduleDirty);
    }

    [Fact]
    public async Task SavingTheSchedule_PutsOneScheduleForTheModule()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.ScheduleInterval = "90";
        Assert.True(vm.ScheduleDirty);

        await vm.SaveScheduleCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("PUT /api/apiker/modules/m1/schedule", handler.Requests);
        Assert.Contains(handler.Bodies, body => body.Contains("\"intervalMinutes\":90", StringComparison.Ordinal));
        Assert.All(handler.Sources.Where(source => source.Kind == "url"), source => Assert.Equal(90, source.IntervalMinutes));
        Assert.False(vm.ScheduleDirty);
    }

    [Fact]
    public async Task SavingTheSourceName_StoresTheOverride_AndABlankDraftClearsIt()
    {
        var (vm, handler) = await CreateLoadedAsync();
        var row = vm.SourceRows[0];
        Assert.Equal("Orders Prod", row.EffectiveName);

        await vm.EditSourceNameCommand.Execute(row).FirstAsync().ToTask();
        row.NameDraft = "Orders Public";
        await vm.SaveSourceNameCommand.Execute(row).FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body => body.Contains("\"name\":\"Orders Public\"", StringComparison.Ordinal));
        Assert.Equal("Orders Public", row.EffectiveName);
        Assert.False(row.EditingName);

        await vm.EditSourceNameCommand.Execute(row).FirstAsync().ToTask();
        row.NameDraft = "";
        await vm.SaveSourceNameCommand.Execute(row).FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body => body.Contains("\"name\":null", StringComparison.Ordinal));
        Assert.Equal("Orders API", row.EffectiveName);
    }

    [Fact]
    public async Task EditingTheSourceUrl_SavesItInPlace_AndCancelKeepsTheStoredOne()
    {
        var (vm, handler) = await CreateLoadedAsync();
        var row = vm.SourceRows[0];

        await vm.EditSourceUrlCommand.Execute(row).FirstAsync().ToTask();
        Assert.Equal("https://example.com/orders.json", row.UrlDraft);
        row.UrlDraft = "https://example.com/orders-v2.json";
        await vm.SaveSourceUrlCommand.Execute(row).FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body => body.Contains("orders-v2.json", StringComparison.Ordinal));
        Assert.Equal("https://example.com/orders-v2.json", row.UrlText);
        Assert.False(row.EditingUrl);

        await vm.EditSourceUrlCommand.Execute(row).FirstAsync().ToTask();
        row.UrlDraft = "https://example.com/never-saved.json";
        await vm.CancelSourceUrlCommand.Execute(row).FirstAsync().ToTask();

        Assert.False(row.EditingUrl);
        Assert.Equal("https://example.com/orders-v2.json", row.UrlText);
    }

    [Fact]
    public async Task SavingANonHttpUrl_IsRefused_WithoutARequest()
    {
        var (vm, handler) = await CreateLoadedAsync();
        var row = vm.SourceRows[0];
        await vm.EditSourceUrlCommand.Execute(row).FirstAsync().ToTask();
        row.UrlDraft = "ftp://example.com/spec.json";
        var before = handler.Requests.Count;

        await vm.SaveSourceUrlCommand.Execute(row).FirstAsync().ToTask();

        Assert.Equal(before, handler.Requests.Count);
        Assert.True(vm.StatusIsError);
        Assert.True(row.EditingUrl);
    }

    [Fact]
    public async Task ResolvingTheChain_PostsAndReloadsTheDetail()
    {
        var (vm, handler) = await CreateLoadedAsync();

        await vm.ResolveSourcesCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("POST /api/apiker/modules/m1/spec-sources/resolve", handler.Requests);
        Assert.Contains("GET /api/apiker/modules/m1", handler.Requests);
    }

    [Fact]
    public async Task TheMutationGuardOfTheActiveEnvironmentIsIndicated()
    {
        var (vm, handler) = Create();
        handler.Environments[0] = handler.Environments[0] with { BlocksMutations = true };
        await vm.LoadAsync();
        vm.SelectedModule = vm.ModuleRows.Single(row => row.Id == "m1");
        await vm.PendingDetailLoad!;

        Assert.True(vm.IsMutationGuarded);
        Assert.Contains("Dev", vm.MutationGuardNotice);
        Assert.Contains("GET", vm.MutationGuardNotice);
    }

    [Fact]
    public async Task TogglingTheGuardCheckboxUpdatesTheIndicator()
    {
        var (vm, _) = await CreateLoadedAsync();
        Assert.False(vm.IsMutationGuarded);

        vm.EnvironmentDrafts[0].BlocksMutations = true;

        Assert.True(vm.IsMutationGuarded);
        Assert.Contains("Dev", vm.MutationGuardNotice);
    }

    [Fact]
    public async Task SaveEnvironments_PersistsTheMutationGuard()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.EnvironmentDrafts[0].BlocksMutations = true;

        await vm.SaveEnvironmentsCommand.Execute().FirstAsync().ToTask();

        Assert.True(handler.Environments[0].BlocksMutations);
    }

    [Fact]
    public async Task ReimportSourceFileAsync_ReplacesTheSourceInPlace()
    {
        var (vm, handler) = await CreateLoadedAsync();
        var row = vm.SourceRows.Single(source => source.Id == "s3");
        var path = Path.Combine(Path.GetTempPath(), $"apiker-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, "{\"openapi\":\"3.0.3\"}");
        try
        {
            await vm.ReimportSourceFileAsync(row, path);
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Contains("PUT /api/apiker/spec-sources/s3/file", handler.Requests);
        Assert.Equal("reimported.json", vm.SourceRows.Single(source => source.Id == "s3").FileName);
    }

    [Fact]
    public async Task DeleteSourceAsync_RemovesTheSource()
    {
        var (vm, handler) = await CreateLoadedAsync();

        await vm.DeleteSourceAsync(vm.SourceRows.Single(source => source.Id == "s1"));

        Assert.Contains("DELETE /api/apiker/spec-sources/s1", handler.Requests);
        Assert.DoesNotContain(vm.SourceRows, source => source.Id == "s1");
    }

    [Fact]
    public async Task AFileSourceWithoutAFileNameNeedsAFile()
    {
        var (vm, handler) = Create();
        handler.Sources[2].FileName = null;
        await vm.LoadAsync();
        vm.SelectedModule = vm.ModuleRows.Single(row => row.Id == "m1");
        await vm.PendingDetailLoad!;

        var row = vm.SourceRows.Single(source => source.Id == "s3");
        Assert.True(row.NeedsFile);
        Assert.False(row.CanReimportFile);
    }

    [Fact]
    public async Task CreateEndpoint_SendsTheMethodPathNameAndFolder()
    {
        var (vm, handler) = await CreateLoadedAsync();
        await vm.OpenNewEndpointCommand.Execute().FirstAsync().ToTask();
        Assert.True(vm.IsNewEndpointOpen);
        vm.NewEndpointMethod = "POST";
        vm.NewEndpointPath = " /v1/orders ";
        vm.NewEndpointName = "create order";
        vm.NewEndpointFolder = "a/b";

        await vm.CreateEndpointCommand.Execute().FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body => body.Contains("\"pathOrUrl\":\"/v1/orders\"", StringComparison.Ordinal));
        Assert.Contains(handler.Bodies, body => body.Contains("\"folder\":\"a/b\"", StringComparison.Ordinal));
        Assert.Contains(vm.RequestRows, row => row.Id == "req-new");
        Assert.False(vm.IsNewEndpointOpen);
    }

    [Fact]
    public async Task CreateEndpoint_RefusesABadPath_WithoutARequest()
    {
        var (vm, handler) = await CreateLoadedAsync();
        await vm.OpenNewEndpointCommand.Execute().FirstAsync().ToTask();
        vm.NewEndpointPath = "v1/orders";
        var before = handler.Requests.Count;

        await vm.CreateEndpointCommand.Execute().FirstAsync().ToTask();

        Assert.Equal(before, handler.Requests.Count);
        Assert.True(vm.StatusIsError);
        Assert.True(vm.IsNewEndpointOpen);
    }

    [Fact]
    public async Task TheTrackingBadgeFollowsTheSpecSource()
    {
        var (vm, _) = await CreateLoadedAsync();

        // The stub module has URL sources, so only the manual request is marked, as detached.
        Assert.True(vm.HasUrlSources);
        var manual = vm.RequestRows.Single(row => row.Id == "r2");
        Assert.True(manual.IsDetached);
        Assert.False(manual.IsManualOnly);
        Assert.False(vm.RequestRows.Single(row => row.Id == "r1").ShowsTrackingBadge);
        await vm.OpenNewEndpointCommand.Execute().FirstAsync().ToTask();
        Assert.Contains("OpenAPI URL source", vm.NewEndpointWarning);
    }

    [Fact]
    public async Task TheTrackingBadgeIsManualForAFileSource_AndHiddenWithoutAnySource()
    {
        var (vm, handler) = Create();
        handler.Sources.Clear();
        handler.Sources.Add(new SourceState("s3", "file", null, "Uploaded", null, false, null));
        await vm.LoadAsync();
        vm.SelectedModule = vm.ModuleRows.Single(row => row.Id == "m1");
        await vm.PendingDetailLoad!;

        var manual = vm.RequestRows.Single(row => row.Id == "r2");
        Assert.True(manual.IsManualOnly);
        Assert.False(manual.IsDetached);

        handler.Sources.Clear();
        await vm.LoadAsync();

        Assert.False(vm.RequestRows.Single(row => row.Id == "r2").ShowsTrackingBadge);
    }

    [Fact]
    public async Task ARequestRow_ShowsTheMethodAsItsOwnBadge_AndDropsItFromTheName()
    {
        var (vm, handler) = Create();
        handler.StoredRequests.Add(new RequestState("r3", "GET /v1/applications", "manual", "GET", "/v1/applications", null));
        await vm.LoadAsync();
        vm.SelectedModule = vm.ModuleRows.Single(row => row.Id == "m1");
        await vm.PendingDetailLoad!;

        var row = vm.RequestRows.Single(candidate => candidate.Id == "r3");
        Assert.Equal("GET", row.Method);
        Assert.Equal("/v1/applications", row.DisplayName);
        Assert.Equal("#34d399", row.MethodColor);
        // A name that does not start with its own method is shown as stored.
        Assert.Equal("hand written", vm.RequestRows.Single(candidate => candidate.Id == "r2").DisplayName);
    }

    [Fact]
    public void AMethodBadge_KeepsItsOwnColourPerMethod_AndStaysMutedForHeadAndOptions()
    {
        Assert.Equal("#fbbf24", Row("x", "POST").MethodColor);
        Assert.Equal("#38bdf8", Row("x", "PUT").MethodColor);
        Assert.Equal("#a78bfa", Row("x", "PATCH").MethodColor);
        Assert.Equal("#f87171", Row("x", "DELETE").MethodColor);
        Assert.Equal("#9ca3af", Row("x", "HEAD").MethodColor);
        Assert.Equal("#9ca3af", Row("x", "OPTIONS").MethodColor);
        // The prefix is only dropped when it is the row's own method.
        Assert.Equal("GET /x", Row("GET /x", "POST").DisplayName);
    }

    [Fact]
    public async Task SelectingARequest_FillsThePanelDrafts()
    {
        var (vm, _) = await CreateLoadedAsync();

        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");

        Assert.True(vm.HasSelectedRequest);
        Assert.Equal("GET", vm.RequestMethodDraft);
        Assert.Equal("/orders", vm.RequestPathDraft);
        Assert.Equal("", vm.RequestBodyDraft);
        Assert.False(vm.RequestPathDirty);
    }

    [Fact]
    public async Task SaveRequestPath_PutsTheDraft_AndReloadsTheSelection()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        vm.RequestMethodDraft = "POST";
        vm.RequestPathDraft = "/orders?page=2";
        Assert.True(vm.RequestPathDirty);

        await vm.SaveRequestPathCommand.Execute().FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body =>
            body.Contains("\"pathOrUrl\":\"/orders?page=2\"", StringComparison.Ordinal)
            && body.Contains("\"method\":\"POST\"", StringComparison.Ordinal));
        // The reload keeps the same request selected, now with the stored values.
        Assert.Equal("r1", vm.SelectedRequest!.Id);
        Assert.Equal("/orders?page=2", vm.RequestPathDraft);
        Assert.False(vm.RequestPathDirty);
    }

    [Fact]
    public async Task CancelRequestPath_RestoresTheStoredDraft()
    {
        var (vm, _) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        vm.RequestMethodDraft = "DELETE";
        vm.RequestPathDraft = "/changed";

        await vm.CancelRequestPathCommand.Execute().FirstAsync().ToTask();

        Assert.Equal("GET", vm.RequestMethodDraft);
        Assert.Equal("/orders", vm.RequestPathDraft);
        Assert.False(vm.RequestPathDirty);
    }

    [Fact]
    public async Task Send_PostsTheDraft_AndShowsTheResponseText()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        vm.RequestBodyDraft = "{\"a\":1}";
        vm.QueryRows.Add(new ApikerQueryRow("page", "2"));

        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        var runBody = handler.Bodies.Last(body => body.Contains("\"requestId\":\"r1\"", StringComparison.Ordinal));
        Assert.Contains("\"page\":\"2\"", runBody, StringComparison.Ordinal);
        Assert.Contains("\"env\":\"Dev\"", runBody, StringComparison.Ordinal);
        var response = vm.ActiveTab!.Response!;
        Assert.Equal("200 OK", response.StatusText);
        Assert.Contains("pong", response.Body, StringComparison.Ordinal);
        Assert.False(response.IsBinary);
        Assert.False(response.HasBytes);
        Assert.Equal("", response.DownloadFileName);
    }

    // A real 1x1 transparent PNG: the smallest valid image the preview can be handed.
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    /// <summary>One binary /run answer, shaped exactly like the backend's ApikerRunResult JSON.</summary>
    private static object BinaryRun(
        string contentType, string bodyBase64, string? contentDisposition = null, bool truncated = false)
        => new
        {
            ok = true,
            statusCode = 200,
            reasonPhrase = "OK",
            headers = contentDisposition is null
                ? new Dictionary<string, string> { ["content-type"] = contentType }
                : new Dictionary<string, string>
                {
                    ["content-type"] = contentType,
                    ["content-disposition"] = contentDisposition,
                },
            body = (string?)null,
            isBinary = true,
            bodyTruncated = truncated,
            durationMs = 5,
            timedOut = false,
            error = (string?)null,
            code = (string?)null,
            bodyBase64,
        };

    [Fact]
    public async Task Send_BinaryImage_DecodesTheBytes_ForThePreview()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        var image = Convert.FromBase64String(TinyPngBase64);
        handler.RunResponse = BinaryRun("image/png", TinyPngBase64);

        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        // The decoded bytes are a real PNG, not an arbitrary blob.
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, image[..4]);
        var response = vm.ActiveTab!.Response!;
        Assert.True(response.IsBinary);
        Assert.True(response.HasBytes);
        Assert.True(response.IsImage);
        Assert.False(response.IsPdf);
        Assert.Equal(image, response.Bytes);
        Assert.Equal(image, response.ImageBytes);
        Assert.Equal("image/png", response.ContentType);
        Assert.Equal($"{image.Length} B", response.SizeText);
        Assert.Equal("response-200.png", response.DownloadFileName);
        Assert.Contains(response.Headers, header => header.Key == "content-type" && header.Value == "image/png");
    }

    [Fact]
    public async Task Send_BinaryPdf_ShowsTheMetadata_AndTheServerFileName()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        var pdf = "%PDF-1.4\n%%EOF\n"u8.ToArray();
        handler.RunResponse = BinaryRun(
            "application/pdf", Convert.ToBase64String(pdf), "attachment; filename=\"report.pdf\"");

        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        var response = vm.ActiveTab!.Response!;
        Assert.True(response.HasBytes);
        Assert.True(response.IsPdf);
        Assert.False(response.IsImage);
        Assert.Null(response.ImageBytes);
        Assert.Equal(pdf, response.Bytes);
        Assert.Equal("application/pdf", response.ContentType);
        Assert.Equal("report.pdf", response.DownloadFileName);
    }

    [Fact]
    public async Task SaveResponse_WritesTheExactBytes()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        var bytes = new byte[] { 0, 1, 2, 127, 128, 254, 255 };
        handler.RunResponse = BinaryRun("application/octet-stream", Convert.ToBase64String(bytes));
        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();
        var path = Path.Combine(Path.GetTempPath(), $"eling-response-{Guid.NewGuid():N}.bin");

        try
        {
            var saved = await vm.SaveResponseToFileAsync(path);

            Assert.True(saved);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Send_TruncatedBinary_MarksTheDownloadAsPartial()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        handler.RunResponse = BinaryRun(
            "application/octet-stream", Convert.ToBase64String(new byte[] { 1, 2, 3 }), truncated: true);

        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        Assert.True(vm.ActiveTab!.Response!.IsTruncated);
        Assert.Equal("response-200.bin", vm.ActiveTab.Response.DownloadFileName);
    }

    [Fact]
    public void TheStoredPathTemplate_KeysQueryValuesByPlaceholder()
    {
        const string template = "/v1/items/{id}?p={{page}}&fixed=2&flag";

        Assert.Equal(["id"], ApikerTemplate.PathParameters(template));
        Assert.Equal(new ApikerQueryParameter("p", "page"), Assert.Single(ApikerTemplate.QueryParameters(template)));
        var inputs = new ApikerPanelInputs
        {
            Path = new Dictionary<string, string> { ["id"] = "7" },
            Query = new Dictionary<string, string> { ["page"] = "3", ["extra"] = "a b" }
        };
        Assert.Equal("/v1/items/7?fixed=2&flag&p=3&extra=a%20b", ApikerTemplate.PreviewUrl(template, inputs).Replace("?p=3&fixed=2&flag", "?fixed=2&flag&p=3"));
    }

    [Fact]
    public async Task SelectingARequest_LoadsItsPresets()
    {
        var (vm, handler) = await CreateLoadedAsync();

        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;

        Assert.Contains("GET /api/apiker/presets", handler.Requests);
        Assert.Equal("Big page", Assert.Single(vm.PresetRows).Name);
    }

    [Fact]
    public async Task SelectingAPreset_FillsThePanelInputs()
    {
        var (vm, _) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;

        vm.SelectedPreset = vm.PresetRows[0];

        Assert.True(vm.HasSelectedPreset);
        Assert.Equal("from preset", vm.RequestBodyDraft);
        var row = Assert.Single(vm.QueryRows);
        Assert.Equal("page", row.Name);
        Assert.Equal("5", row.Value);
    }

    [Fact]
    public async Task EditingInputs_AutosavesTheSelectedPresetOnceAfterTheDebounce()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;
        vm.SelectedPreset = vm.PresetRows[0];
        handler.Bodies.Clear();

        // Two quick edits: the first save is cancelled, the last one lands.
        vm.QueryRows[0].Value = "6";
        vm.QueryRows[0].Value = "7";
        await vm.PendingPresetAutosave!;

        var body = Assert.Single(handler.Bodies);
        using var document = JsonDocument.Parse(body);
        using var inputs = JsonDocument.Parse(document.RootElement.GetProperty("inputs").GetString()!);
        Assert.Equal("7", inputs.RootElement.GetProperty("query").GetProperty("page").GetString());
        Assert.Contains("PUT /api/apiker/presets/preset-1", handler.Requests);
    }

    /// <summary>Selects the preset, changes it on the server, then edits it here.</summary>
    private static async Task<(ApikerViewModel Vm, StubHandler Handler)> CreateConflictAsync()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;
        vm.SelectedPreset = vm.PresetRows[0];
        handler.Presets[0] = handler.Presets[0] with { Inputs = "{\"body\":\"from elsewhere\"}", Version = 5 };

        vm.RequestBodyDraft = "mine";
        await vm.PendingPresetAutosave!;
        return (vm, handler);
    }

    [Fact]
    public async Task Autosave_OfAPresetChangedElsewhere_ReportsAConflict_AndKeepsTheServerCopy()
    {
        var (vm, handler) = await CreateConflictAsync();

        Assert.True(vm.HasPresetConflict);
        Assert.Contains("from elsewhere", handler.Presets[0].Inputs);
        Assert.Equal("mine", vm.RequestBodyDraft);
    }

    [Fact]
    public async Task TakeServerPreset_LoadsTheServerCopy_AndClearsTheConflict()
    {
        var (vm, handler) = await CreateConflictAsync();

        await vm.TakeServerPresetCommand.Execute().FirstAsync().ToTask();

        Assert.False(vm.HasPresetConflict);
        Assert.Equal("from elsewhere", vm.RequestBodyDraft);

        // The new version was adopted, so the next edit saves normally.
        vm.RequestBodyDraft = "edited again";
        await vm.PendingPresetAutosave!;
        Assert.False(vm.HasPresetConflict);
        Assert.Contains("edited again", handler.Presets[0].Inputs);
    }

    [Fact]
    public async Task KeepMinePreset_OverwritesTheServerCopy_AndClearsTheConflict()
    {
        var (vm, handler) = await CreateConflictAsync();

        await vm.KeepMinePresetCommand.Execute().FirstAsync().ToTask();

        Assert.False(vm.HasPresetConflict);
        Assert.Contains("mine", handler.Presets[0].Inputs);
    }

    [Fact]
    public async Task SwitchingPresetsDuringTheDebounce_SavesTheEditedPresetsOwnInputs()
    {
        var (vm, handler) = await CreateLoadedAsync();
        handler.Presets.Add(new PresetState("preset-2", "r1", "Other", "{\"body\":\"other\"}"));
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;
        vm.SelectedPreset = vm.PresetRows[0];

        vm.RequestBodyDraft = "edited first";
        vm.SelectedPreset = vm.PresetRows[1];
        await vm.PendingPresetAutosave!;

        Assert.Contains("edited first", handler.Presets[0].Inputs);
        Assert.Contains("other", handler.Presets[1].Inputs);
    }

    [Fact]
    public async Task SavePreset_CreatesItFromThePanelInputs_AndSelectsIt()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;
        vm.NewPresetName = "Mine";
        vm.RequestBodyDraft = "{\"a\":1}";

        await vm.SavePresetCommand.Execute().FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body =>
            body.Contains("\"name\":\"Mine\"", StringComparison.Ordinal)
            && body.Contains("requestId", StringComparison.Ordinal));
        Assert.Contains(vm.PresetRows, row => row.Name == "Mine");
        Assert.Equal("Mine", vm.SelectedPreset?.Name);
    }

    [Fact]
    public async Task RenamePreset_SavesTheNewName_AndReloads()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;

        await vm.OpenRenamePresetCommand.Execute(vm.PresetRows[0]).FirstAsync().ToTask();
        Assert.True(vm.ShowPresetNameDialog);
        Assert.Equal("Big page", vm.PresetNameDraft);
        vm.PresetNameDraft = "Renamed";
        await vm.ConfirmPresetNameCommand.Execute().FirstAsync().ToTask();

        Assert.False(vm.ShowPresetNameDialog);
        Assert.Contains(handler.Bodies, body => body.Contains("\"name\":\"Renamed\"", StringComparison.Ordinal));
        Assert.Contains(vm.PresetRows, row => row.Name == "Renamed");
    }

    [Fact]
    public async Task DuplicatePreset_PostsTheDraftName()
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;

        await vm.OpenDuplicatePresetCommand.Execute(vm.PresetRows[0]).FirstAsync().ToTask();
        Assert.Equal("Big page (copy)", vm.PresetNameDraft);
        await vm.ConfirmPresetNameCommand.Execute().FirstAsync().ToTask();

        Assert.Contains(handler.Bodies, body => body.Contains("\"name\":\"Big page (copy)\"", StringComparison.Ordinal));
        Assert.Contains(vm.PresetRows, row => row.Id == "preset-copy");
    }

    [Fact]
    public async Task DeletePreset_AsksFirst_ThenRemovesIt()
    {
        var (vm, _) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == "r1");
        await vm.PendingPresetLoad!;

        await vm.OpenDeletePresetCommand.Execute(vm.PresetRows[0]).FirstAsync().ToTask();
        Assert.True(vm.ShowDeletePresetDialog);
        Assert.Contains("Big page", vm.DeletePresetText);

        await vm.ConfirmDeletePresetCommand.Execute().FirstAsync().ToTask();

        Assert.False(vm.ShowDeletePresetDialog);
        Assert.Empty(vm.PresetRows);
    }

    private static async Task<(ApikerViewModel Vm, StubHandler Handler)> OpenAsync(string id = "r1")
    {
        var (vm, handler) = await CreateLoadedAsync();
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == id);
        await vm.PendingPresetLoad!;
        return (vm, handler);
    }

    private static void Open(ApikerViewModel vm, string id) =>
        vm.SelectedRequest = vm.RequestRows.Single(row => row.Id == id);

    [Fact]
    public async Task TypedInputs_SurviveATabChange()
    {
        var (vm, _) = await OpenAsync();
        vm.RequestBodyDraft = "typed";
        vm.AddQueryParam();
        vm.QueryRows[0].Name = "q";
        vm.QueryRows[0].Value = "1";
        vm.RequestPathDraft = "/orders/new";

        Open(vm, "r2");
        Assert.Empty(vm.QueryRows);
        vm.ActivateTab(vm.Tabs[0]);

        Assert.Equal("typed", vm.RequestBodyDraft);
        Assert.Equal("1", Assert.Single(vm.QueryRows).Value);
        Assert.Equal("/orders/new", vm.RequestPathDraft);
    }

    [Fact]
    public async Task AResult_GoesToTheTabThatSentIt()
    {
        var (vm, handler) = await OpenAsync();
        handler.RunGate = new TaskCompletionSource();
        var sending = vm.SendRequestCommand.Execute().FirstAsync().ToTask();
        var tab = vm.ActiveTab!;
        Open(vm, "r2");

        handler.RunGate.SetResult();
        await sending;

        Assert.False(vm.ActiveTab!.HasResponse);
        Assert.Equal("200 OK", tab.Response!.StatusText);
        Assert.False(tab.IsSending);
    }

    [Fact]
    public async Task PathParameters_DisableSend_AndAreSentAsVariables()
    {
        var (vm, handler) = await CreateLoadedAsync();
        handler.StoredRequests[1] = handler.StoredRequests[1] with { PathOrUrl = "/orders/{id}?p={{page}}" };
        await vm.LoadAsync();
        Open(vm, "r2");
        Assert.False(vm.CanSend);
        Assert.Equal("Fill id to send.", vm.MissingText);

        vm.PathRows[0].Value = "7";
        var row = Assert.Single(vm.QueryRows);
        Assert.Equal("p", row.Name);
        row.Value = "3";
        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        var run = handler.Bodies.Last(body => body.Contains("\"requestId\":\"r2\"", StringComparison.Ordinal));
        Assert.Contains("\"variables\":{\"id\":\"7\"}", run, StringComparison.Ordinal);
        Assert.Contains("\"query\":{\"page\":\"3\"}", run, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FormFields_AreSentWithTheBodyType()
    {
        var (vm, handler) = await OpenAsync("r2");
        vm.BodyChoice = vm.BodyChoices.Single(choice => choice.Value == "urlencoded");
        var field = Assert.Single(vm.FormRows);
        field.Name = "user";
        field.Value = "a";

        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        var run = handler.Bodies.Last();
        Assert.Contains("\"bodyType\":\"urlencoded\"", run, StringComparison.Ordinal);
        Assert.Contains("\"formFields\":[{\"name\":\"user\",\"value\":\"a\",\"enabled\":true,\"isFile\":false}]", run, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChildModule_RunsWithAnInheritedEnvironment()
    {
        var (vm, handler) = await CreateLoadedAsync();
        handler.ChildRequest = true;
        await vm.LoadAsync();
        vm.SelectedTreeRow = vm.ModuleRows.Single(row => row.Id == "r9");

        Assert.Equal("Default (Dev)", vm.SelectedEnvironment!.Label);
        Assert.Equal("Base: http://localhost:5000", vm.BaseText);
        Assert.True(vm.CanSend);
    }

    [Fact]
    public async Task ClosingTabs_HandsOverToTheLastOne()
    {
        var (vm, _) = await OpenAsync();
        Open(vm, "r2");

        vm.CloseTab(vm.ActiveTab);
        Assert.Equal("r1", vm.ActiveTab!.Id);
        Assert.Equal("r1", vm.SelectedRequest!.Id);

        vm.CloseTab(vm.ActiveTab);
        Assert.Empty(vm.Tabs);
        Assert.Null(vm.SelectedRequest);
        Assert.True(vm.ShowsNothing);
    }

    [Fact]
    public async Task UnsavedSettings_WaitInTheirTab_AndClosingItAsks()
    {
        var (vm, _) = await CreateLoadedAsync();
        vm.OpenModuleSettings(vm.ModuleRows.Single(row => row.Id == "m1"));
        var tab = vm.ActiveTab!;
        vm.GeneralName = "typed";

        vm.OpenModuleSettings(vm.ModuleRows.Single(row => row.Id == "m3"));
        await vm.PendingDetailLoad!;
        vm.ActivateTab(tab);
        await vm.PendingDetailLoad!;
        Assert.Equal("typed", vm.GeneralName);

        vm.CloseTab(tab);
        Assert.True(vm.Dialog.IsOpen);
        Assert.Contains(tab, vm.Tabs);
    }

    [Fact]
    public async Task AFailedRun_ShowsWhy()
    {
        var (vm, handler) = await OpenAsync();
        handler.RunResponse = new { ok = false, statusCode = 0, headers = new Dictionary<string, string>(), durationMs = 9, timedOut = true, error = "No answer." };

        await vm.SendRequestCommand.Execute().FirstAsync().ToTask();

        var response = vm.ActiveTab!.Response!;
        Assert.True(response.IsFailure);
        Assert.Equal("Request timed out", response.FailureTitle);
        Assert.Equal("No answer.", response.Error);
    }

    private static ApikerRequestRow Row(string name, string method, string source = "manual",
        bool hasSpecSource = true, bool hasUrlSource = true) =>
        new(
            new ApikerRequestDto
            {
                Id = "r",
                Name = name,
                Source = source,
                Steps = [new ApikerStepDto { Method = method, PathOrUrl = "/x" }],
            },
            hasSpecSource,
            hasUrlSource);
}
