using System.Net;
using System.Net.Http;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Apiker page: the module tree flattened in reading order, with the
/// module description shown in parentheses beside the name.
/// </summary>
public class ApikerViewModelTests
{
    private const string TreeJson = """
        [{"id":"m1","name":"Orders","parentId":null,"description":"Order APIs",
          "children":[{"id":"m2","name":"Admin","parentId":"m1","description":"","children":[]},
                      {"id":"m4","name":"Deep","parentId":"m1","description":null,
                       "children":[{"id":"m5","name":"Leaf","parentId":"m4","description":"leaf ops","children":[]}]}]},
         {"id":"m3","name":"Root","parentId":null,"description":null,"children":[]}]
        """;

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Envelope(TreeJson))
            });
        }
    }

    private static (ApikerViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new ApikerViewModel(api, NullLogger<ApikerViewModel>.Instance), handler);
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
    public async Task LoadAsync_ReportsAFailure()
    {
        var failing = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(new FailingHandler()) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        var vm2 = new ApikerViewModel(failing, NullLogger<ApikerViewModel>.Instance);
        await vm2.LoadAsync();

        Assert.True(vm2.StatusIsError);
        Assert.Contains("Failed to load the Apiker tree", vm2.StatusMessage);
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}
