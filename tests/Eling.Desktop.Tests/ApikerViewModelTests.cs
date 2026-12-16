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
    private sealed record HeaderState(string Name, string Value, bool Enabled);

    private sealed record EnvState(string Id, string Name, string BaseUrl, bool IsDefault);

    private sealed class StubHandler : HttpMessageHandler
    {
        public string ModuleName { get; set; } = "Orders";
        public string? ModuleDescription { get; set; } = "Order APIs";
        public List<HeaderState> Headers { get; private set; } = [new("X-Trace", "1", true)];
        public List<EnvState> Environments { get; private set; } = [new("e1", "Dev", "http://localhost:5000", true)];

        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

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

            if (request.Method == HttpMethod.Get && path.Contains("/modules/", StringComparison.Ordinal))
            {
                return Json(Envelope(DetailJson()));
            }

            if (request.Method == HttpMethod.Put && path.EndsWith("/environments", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body!);
                Environments = document.RootElement.GetProperty("environments").EnumerateArray()
                    .Select(element => new EnvState(
                        element.GetProperty("id").GetString() ?? "",
                        element.GetProperty("name").GetString() ?? "",
                        element.GetProperty("baseUrl").GetString() ?? "",
                        element.GetProperty("isDefault").GetBoolean()))
                    .ToList();
                return Json(Envelope(JsonSerializer.Serialize(Environments.Select(EnvJson))));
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
            createdAt = "2026-12-16T05:00:00Z",
            updatedAt = "2026-12-16T05:00:00Z"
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

        private string DetailJson() => JsonSerializer.Serialize(new
        {
            module = ModuleJson(),
            requests = Array.Empty<object>(),
            environments = Environments.Select(EnvJson),
            specSources = Array.Empty<object>()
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
        Assert.Equal(["m1", "m2", "m4", "m5", "m3"], vm.ModuleRows.Select(row => row.Id));
        Assert.Equal("Orders (Order APIs)", vm.ModuleRows[0].Label);
        Assert.Equal("Admin", vm.ModuleRows[1].Label);
        Assert.Equal("Leaf (leaf ops)", vm.ModuleRows[3].Label);
        Assert.Equal("Root", vm.ModuleRows[4].Label);
        Assert.Equal([0, 1, 1, 2, 0], vm.ModuleRows.Select(row => row.Depth));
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
    public async Task SelectingAModule_FillsEveryFormDraft_AndOffersNoParentFromItsOwnSubtree()
    {
        var (vm, _) = await CreateLoadedAsync();

        Assert.Equal("Orders", vm.GeneralName);
        Assert.Equal("Order APIs", vm.GeneralDescription);
        Assert.Equal([null, "m3"], vm.ParentOptions.Select(option => option.Id));
        Assert.Equal("(root)", vm.GeneralParent!.Label);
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
}
