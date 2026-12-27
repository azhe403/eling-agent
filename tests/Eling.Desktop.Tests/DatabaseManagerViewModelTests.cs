using System.Net;
using System.Text;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>Adding, editing, testing, deleting and importing database connections.</summary>
public class DatabaseManagerViewModelTests
{
    private static readonly DatabaseConnectionDto Stored = new(
        "c2", "Orders", "MySql", "Production", Group: "shop", AllowAgentDrop: true, AllowRedisSet: true,
        Details: new DatabaseConnectionDetailsDto("db.local", 3306, null, "root", null));

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Data { get; set; } = "{}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var envelope = Status == HttpStatusCode.OK
                ? "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + Data + "}"
                : "{\"code\":\"bad\",\"message\":\"name is taken\",\"data\":null}";
            return new HttpResponseMessage(Status) { Content = new StringContent(envelope, Encoding.UTF8, "application/json") };
        }
    }

    private int _reloads;

    private DatabaseManagerViewModel Create(StubHandler handler)
    {
        var client = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return new DatabaseManagerViewModel(client, NullLogger.Instance, () => [], () => { _reloads++; return Task.CompletedTask; });
    }

    [Fact]
    public async Task Save_EditKeepsStoredPasswordAndEveryFlag()
    {
        var handler = new StubHandler();
        var manager = Create(handler);
        manager.Edit(Stored);

        await manager.SaveAsync();

        Assert.Equal("PUT /api/databases/c2", handler.Requests.Single());
        var body = handler.Bodies.Single();
        Assert.Contains("\"password\":null", body);
        Assert.Contains("\"allowAgentDrop\":true", body);
        Assert.Contains("\"allowRedisSet\":true", body);
        Assert.Contains("\"group\":\"shop\"", body);
        Assert.DoesNotContain("connectionString", body);
        Assert.False(manager.IsOpen);
        Assert.Equal(1, _reloads);
    }

    [Fact]
    public async Task Save_FailureKeepsTheFormAndShowsWhy()
    {
        var handler = new StubHandler { Status = HttpStatusCode.BadRequest };
        var manager = Create(handler);
        manager.New();
        manager.Form!.FilePath = "/data/app.db";

        await manager.SaveAsync();

        Assert.Equal("app@local", manager.Form!.Name);
        Assert.Equal("/data/app.db", manager.Form.FilePath);
        Assert.Equal("name is taken", manager.Error);
        Assert.Equal(0, _reloads);
    }

    [Fact]
    public async Task Test_EditLaysTheFieldsOverTheStoredConnection()
    {
        var handler = new StubHandler { Data = """{"ok":true,"message":"connected","latencyMs":4}""" };
        var manager = Create(handler);
        manager.Edit(Stored);

        await manager.TestAsync();

        Assert.Equal("POST /api/databases/c2/test", handler.Requests.Single());
        Assert.True(manager.IsTestOk);
        Assert.Equal("OK connected (4ms)", manager.TestText);
    }

    [Fact]
    public void Port_OutOfRangeBlocksSaving()
    {
        var form = new DatabaseConnectionFormViewModel(Stored, []) { Port = "70000" };

        Assert.True(form.IsPortInvalid);
        Assert.False(form.IsReady);
    }

    [Fact]
    public async Task Delete_AsksFirst()
    {
        var handler = new StubHandler();
        var manager = Create(handler);

        manager.AskDelete(Stored);
        Assert.Empty(handler.Requests);
        await manager.DeleteAsync();

        Assert.Equal("DELETE /api/databases/c2", handler.Requests.Single());
        Assert.False(manager.IsOpen);
    }

    [Fact]
    public async Task Import_SendsTheTickedKeysAfterTheConfirmation()
    {
        var handler = new StubHandler
        {
            Data = """[{"settingsKey":"A","name":"a","maskedConnectionString":"***","provider":"Sqlite","rejectionReason":null}]""",
        };
        var manager = Create(handler);
        await manager.DetectAsync();
        manager.Detected.Single().IsSelected = true;

        await manager.ImportAsync();
        Assert.Single(handler.Requests);

        manager.AskImport();
        handler.Data = """[{"settingsKey":"A","name":"a","imported":true,"reason":null}]""";
        await manager.ImportAsync();

        Assert.Contains("""{"settingsKeys":["A"]}""", handler.Bodies);
        Assert.False(manager.IsOpen);
        Assert.Equal(1, _reloads);
    }
}
