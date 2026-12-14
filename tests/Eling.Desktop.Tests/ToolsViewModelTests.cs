using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Tools page: grouping/order, search, per-tool toggles (protected tools
/// excluded) and the per-group master switch.
/// </summary>
public class ToolsViewModelTests
{
    private sealed record ToolState(
        string Name,
        string Group,
        string Description,
        bool Enabled,
        bool Protected);

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly List<ToolState> _tools =
        [
            new("memory_recall", "memory", "Recall memories", true, false),
            new("memory_save", "memory", "Save a memory", false, false),
            new("session_start", "memory", "Start a session", true, true),
            new("codebase_search", "codebase", "Search code", true, false),
            new("weird_tool", "zzz", "An extra group", false, false)
        ];

        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            }

            if (request.Method == HttpMethod.Put && request.Content is not null)
            {
                var body = await request.Content.ReadAsStringAsync(cancellationToken);
                lock (Bodies)
                {
                    Bodies.Add(body);
                }

                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                var enabled = root.GetProperty("enabled").GetBoolean();
                if (root.TryGetProperty("toolName", out var toolName)
                    && toolName.ValueKind == JsonValueKind.String)
                {
                    var name = toolName.GetString();
                    for (var i = 0; i < _tools.Count; i++)
                    {
                        if (_tools[i].Name == name) _tools[i] = _tools[i] with { Enabled = enabled };
                    }
                }
                else if (root.TryGetProperty("group", out var group)
                         && group.ValueKind == JsonValueKind.String)
                {
                    var key = group.GetString();
                    for (var i = 0; i < _tools.Count; i++)
                    {
                        if (_tools[i].Group == key && !_tools[i].Protected)
                        {
                            _tools[i] = _tools[i] with { Enabled = enabled };
                        }
                    }
                }
            }

            var rows = _tools.Select(tool => new
            {
                name = tool.Name,
                group = tool.Group,
                description = tool.Description,
                enabled = tool.Enabled,
                isProtected = tool.Protected
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Envelope(JsonSerializer.Serialize(rows)))
            };
        }
    }

    private static (ToolsViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new ToolsViewModel(api, NullLogger<ToolsViewModel>.Instance), handler);
    }

    [Fact]
    public async Task LoadAsync_GroupsToolsInDashboardOrder_WithExtrasLast()
    {
        var (vm, _) = Create();

        await vm.LoadAsync();

        Assert.Equal(["memory", "codebase", "zzz"], vm.Groups.Select(group => group.Key));
        Assert.Equal(3, vm.Groups[0].Members.Count);
        Assert.Contains("of 5 tools enabled", vm.EnabledSummary);
    }

    [Fact]
    public async Task Query_FiltersByNameOrDescription()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();

        vm.Query = "search code";

        var group = Assert.Single(vm.Groups);
        Assert.Equal("codebase", group.Key);
        Assert.Equal("codebase_search", Assert.Single(group.Members).Name);
    }

    [Fact]
    public async Task ToggleTool_SendsTheFlip_AndAppliesTheAnswer()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        var row = vm.Groups.SelectMany(group => group.Members).Single(tool => tool.Name == "memory_save");

        await vm.ToggleToolCommand.Execute(row).FirstAsync().ToTask();

        var body = Assert.Single(handler.Bodies);
        Assert.Contains("\"toolName\":\"memory_save\"", body);
        Assert.Contains("\"enabled\":true", body);
        Assert.True(vm.Groups.SelectMany(group => group.Members).Single(tool => tool.Name == "memory_save").Enabled);
    }

    [Fact]
    public async Task ProtectedTool_IsNeverToggled()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        var row = vm.Groups.SelectMany(group => group.Members).Single(tool => tool.Name == "session_start");

        await vm.ToggleToolCommand.Execute(row).FirstAsync().ToTask();

        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task ToggleGroup_FromMixed_EnablesEveryToggleableMember()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        var group = vm.Groups.First(candidate => candidate.Key == "memory");
        Assert.True(group.IsMixed);

        await vm.ToggleGroupCommand.Execute(group).FirstAsync().ToTask();

        var body = Assert.Single(handler.Bodies);
        Assert.Contains("\"group\":\"memory\"", body);
        Assert.Contains("\"enabled\":true", body);
        var refreshed = vm.Groups.First(candidate => candidate.Key == "memory");
        Assert.True(refreshed.MasterCheckState);
    }
}
