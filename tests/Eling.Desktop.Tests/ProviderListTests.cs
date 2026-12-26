using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The provider list in Settings: order, the form inside a row, statuses, and what happens when the backend refuses.</summary>
public class ProviderListTests
{
    private readonly ProviderTestBackend _backend = new() { IsClaudeCodeEnabled = true };

    private ChatProvidersViewModel Create(ILogger<ElingApiClient>? logger = null) =>
        new(_backend.CreateApi(logger), logger ?? NullLogger<ElingApiClient>.Instance);

    private async Task<ChatProvidersViewModel> LoadAsync()
    {
        var list = Create();
        await list.Load();
        await WaitAsync(() => list.Rows.All(row => row.StatusText != "Checking…"));
        return list;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 1000, "The expected state was not reached.");
            await Task.Delay(10);
        }
    }

    private static string Names(ChatProvidersViewModel list) => string.Join(",", list.Rows.Select(row => row.Name));

    [Fact]
    public async Task Load_ShowsTheOrder_AndMarksTheFirstUsableRowDefault()
    {
        _backend.Add("off", "Off", enabled: false);
        _backend.Add("claude", "Claude", "claude-code");
        _backend.Add("api", "Api", model: "qwen3");

        var list = await LoadAsync();

        Assert.Equal("Off,Claude,Api", Names(list));
        Assert.Equal([false, true, false], list.Rows.Select(row => row.IsDefault));
        Assert.False(list.Rows[0].CanMoveUp);
        Assert.True(list.Rows[0].CanMoveDown);
        Assert.False(list.Rows[2].CanMoveDown);

        await list.ToggleClaudeCode();

        Assert.True(list.Rows[2].IsDefault);
        Assert.Contains("\"claudeCodeEnabled\":false", _backend.Requests.Last(request => request.StartsWith("PUT")));
    }

    [Fact]
    public async Task Load_DoesNotWaitForStatuses_AndEachRowGetsItsOwn()
    {
        _backend.Add("slow", "Slow");
        _backend.Add("claude", "Claude", "claude-code");
        _backend.Statuses["claude"] = """{"state":"not_signed_in","message":"x","version":"2.1.358","path":"/usr/bin/claude"}""";
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.Delay = call => call.EndsWith("/slow/status") ? gate.Task : Task.CompletedTask;
        var list = Create();

        await list.Load();
        await WaitAsync(() => list.Rows[1].StatusText == "Not signed in");

        Assert.Equal("Checking…", list.Rows[0].StatusText);
        Assert.Contains("2.1.358", list.Rows[1].Summary);
        Assert.Contains("in your own terminal", list.Rows[1].StatusHelp);
        gate.SetResult();
        await WaitAsync(() => list.Rows[0].StatusText == "Set up");
    }

    [Fact]
    public async Task Move_SavesTheWholeOrder_AndMovesTheDefault()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        var list = await LoadAsync();

        await list.MoveUpAsync(list.Rows[1]);

        Assert.Equal("B,A", Names(list));
        Assert.True(list.Rows[0].IsDefault);
        Assert.Contains("""PUT /api/agent/provider/profiles/order {"ids":["b","a"]}""", _backend.Requests);
    }

    [Fact]
    public async Task Move_WhileASaveRuns_EndsWithTheLastOrderOnTheServer()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        _backend.Add("c", "C");
        var list = await LoadAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.Delay = call => call.EndsWith("/order") ? gate.Task : Task.CompletedTask;

        var first = list.MoveDownAsync(list.Rows[0]);
        var second = list.MoveDownAsync(list.Rows[1]);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal("B,C,A", Names(list));
        Assert.Equal(["b", "c", "a"], _backend.Profiles.Select(profile => (string)profile["id"]!));
    }

    [Fact]
    public async Task Move_Conflict_ShowsTheServersListAndSaysSo()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        var list = await LoadAsync();
        // Another client added one: the ids no longer cover the list.
        _backend.Add("c", "C");

        await list.MoveDownAsync(list.Rows[0]);

        Assert.Equal("A,B,C", Names(list));
        Assert.True(list.Rows[0].RowMessage.IsError);
        Assert.Contains("changed somewhere else", list.Rows[0].RowMessage.Text);
    }

    [Fact]
    public async Task Move_Offline_RestoresTheLastSavedOrder()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        var list = await LoadAsync();
        _backend.Override = (_, _) => throw new HttpRequestException("offline");

        await list.MoveDownAsync(list.Rows[0]);

        Assert.Equal("A,B", Names(list));
        Assert.Contains("not reachable", list.Rows[0].RowMessage.Text);
        Assert.True(list.Rows[0].IsDefault);
    }

    [Fact]
    public async Task Load_AnsweredAfterAMove_DoesNotUndoIt()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        var list = await LoadAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.Delay = call => call == "GET /api/agent/provider/profiles" ? gate.Task : Task.CompletedTask;

        var reload = list.Load();
        await list.MoveUpAsync(list.Rows[1]);
        gate.SetResult();
        await reload;

        Assert.Equal("B,A", Names(list));
        Assert.False(list.IsLoading);
    }

    [Fact]
    public async Task Toggle_Refused_GoesBackAndSaysSoOnTheRow()
    {
        _backend.Add("a", "A");
        var list = await LoadAsync();
        _backend.Override = (call, _) => call.StartsWith("PUT") ? ProviderTestBackend.Failure(HttpStatusCode.BadRequest, "Not now") : null;

        await list.Rows[0].ToggleEnabled();

        Assert.True(list.Rows[0].Enabled);
        Assert.Equal("Could not turn it off: Not now", list.Rows[0].RowMessage.Text);
        _backend.Override = null;
        await list.Rows[0].ToggleEnabled();
        Assert.False(list.Rows[0].Enabled);
        Assert.True(list.HasNoUsable);
    }

    [Fact]
    public async Task Add_AsksForTheKind_ThenSavesInsideTheRow()
    {
        var list = await LoadAsync();
        list.ToggleAdd();
        Assert.True(list.IsChoosingKind);
        list.AddApi();
        var row = list.Draft!;
        row.EditName = "Ollama";
        row.EditBaseUrl = " http://127.0.0.1:11434/v1 ";
        row.ApiKey = "secret-key";

        await row.Save();

        Assert.False(list.HasDraft);
        Assert.Same(row, Assert.Single(list.Rows));
        Assert.True(row.IsEditing);
        Assert.Equal("Saved.", row.SaveMessage.Text);
        Assert.Equal("", row.ApiKey);
        var post = Assert.Single(_backend.Requests, request => request.StartsWith("POST"));
        Assert.Contains("\"kind\":\"api\"", post);
        Assert.Contains("\"baseUrl\":\"http://127.0.0.1:11434/v1\"", post);
        Assert.DoesNotContain("programPath", post);
    }

    [Fact]
    public async Task Add_ClaudeCode_OnlyWhileTheInstanceAllowsIt()
    {
        _backend.IsClaudeCodeEnabled = false;
        var list = await LoadAsync();

        list.AddClaudeCode();
        Assert.False(list.HasDraft);

        await list.ToggleClaudeCode();
        list.AddClaudeCode();
        Assert.True(list.Draft!.IsClaudeCode);
    }

    [Fact]
    public async Task Save_Rejected_KeepsTheFormAndTheTypedKey()
    {
        _backend.Add("a", "A");
        var list = await LoadAsync();
        var row = list.Rows[0];
        row.ToggleEdit();
        row.ApiKey = "secret-key";
        _backend.Override = (call, _) => call.StartsWith("PUT") ? ProviderTestBackend.Failure(HttpStatusCode.BadRequest, "The base URL is not valid.") : null;

        await row.Save();

        Assert.Equal("Not saved: The base URL is not valid.", row.SaveMessage.Text);
        Assert.Equal("secret-key", row.ApiKey);
        row.ToggleEdit();
        Assert.Equal("", row.ApiKey);
    }

    [Fact]
    public async Task Save_WithoutAKey_LeavesTheKeyOut_AndClearsAnEmptiedModel()
    {
        _backend.Add("a", "A", model: "old");
        var list = await LoadAsync();
        var row = list.Rows[0];
        row.ToggleEdit();
        row.EditModel = "";

        await row.Save();

        var put = _backend.Requests.Last(request => request.StartsWith("PUT"));
        Assert.DoesNotContain("apiKey", put);
        Assert.Contains("\"model\":\"\"", put);
        Assert.Contains("No model chosen", row.Summary);
    }

    [Fact]
    public async Task ApiKey_IsNeverLogged()
    {
        _backend.Add("a", "A");
        var logger = new ListLogger();
        var list = Create(logger);
        await list.Load();
        var row = list.Rows[0];
        row.ToggleEdit();
        row.ApiKey = "secret-key";

        await row.Test();
        // A backend that quotes the request in its error.
        _backend.Override = (_, body) => ProviderTestBackend.Failure(HttpStatusCode.BadRequest, body);
        await row.Test();
        await row.Save();
        _backend.Override = (_, _) => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("secret-key") };
        await row.Save();
        _backend.Override = null;
        await row.Save();

        Assert.Contains(_backend.Requests, request => request.Contains("secret-key"));
        Assert.NotEmpty(logger.Lines);
        Assert.DoesNotContain(logger.Lines, line => line.Contains("secret-key"));
        Assert.DoesNotContain("secret-key", new ChatProviderChange(ApiKey: "secret-key").ToString());
    }

    [Fact]
    public async Task Test_SendsTheUnsavedValues_AndShowsTheResultBesideTheButton()
    {
        _backend.Add("c", "Claude", "claude-code");
        var list = await LoadAsync();
        var row = list.Rows[0];
        row.ToggleEdit();
        row.EditProgramPath = "/opt/claude";

        await row.Test();

        Assert.Contains(_backend.Requests, request => request.StartsWith("POST /api/agent/provider/profiles/c/test") && request.Contains("/opt/claude"));
        Assert.StartsWith("Works.", row.SaveMessage.Text);
        Assert.Equal(0, _backend.Count("PUT"));
    }

    [Fact]
    public async Task Remove_AsksFirst()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        var list = await LoadAsync();

        list.Rows[0].AskRemove();
        Assert.True(list.Rows[0].IsRemoveAsked);
        Assert.Equal(0, _backend.Count("DELETE"));
        await list.Rows[0].ConfirmRemove();

        Assert.Equal("B", Names(list));
        Assert.True(list.Rows[0].IsDefault);
        Assert.Contains("“A” was removed", list.ListMessage.Text);
    }

    [Fact]
    public async Task Save_OfARowRemovedElsewhere_ReloadsTheList()
    {
        _backend.Add("a", "A");
        _backend.Add("b", "B");
        var list = await LoadAsync();
        var row = list.Rows[0];
        row.ToggleEdit();
        _backend.Profiles.RemoveAt(0);

        await row.Save();

        Assert.Equal("B", Names(list));
        Assert.Contains("already removed", list.ListMessage.Text);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "application/json")]
    [InlineData(HttpStatusCode.OK, "text/html")]
    public async Task OlderBackend_AsksForAnUpdate(HttpStatusCode status, string contentType)
    {
        _backend.Override = (_, _) => new HttpResponseMessage(status) { Content = new StringContent("<html></html>", Encoding.UTF8, contentType) };
        var list = Create();

        await list.Load();

        Assert.True(list.IsUnsupported);
        Assert.False(list.CanAdd);
        Assert.Contains("Update Eling on this instance", list.UnsupportedText);
        Assert.False(list.LoadMessage.HasText);
    }

    [Fact]
    public async Task Offline_CanBeTriedAgain()
    {
        _backend.Add("a", "A");
        _backend.Override = (_, _) => throw new HttpRequestException("offline");
        var list = Create();
        await list.Load();
        Assert.False(list.IsUnsupported);
        Assert.True(list.LoadMessage.IsError);

        _backend.Override = null;
        await list.Load();

        Assert.False(list.LoadMessage.HasText);
        Assert.Single(list.Rows);
    }

    private sealed class ListLogger : ILogger<ElingApiClient>
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue($"{formatter(state, exception)} {exception}");
    }

    [Fact]
    public async Task SavingADraft_AfterAReloadAlreadyShowedIt_KeepsOneRow()
    {
        _backend.Add("a", "A");
        var list = await LoadAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.Delay = call => call.StartsWith("POST") ? gate.Task : Task.CompletedTask;
        list.AddApi();
        var draft = list.Draft!;
        draft.EditName = "New";

        var save = draft.Save();
        await WaitAsync(() => _backend.Count("POST") == 1);
        await list.Load();
        Assert.Equal("A,New", Names(list));
        gate.SetResult();
        await save;

        Assert.Equal("A,New", Names(list));
        Assert.Same(draft, list.Rows[1]);
        await list.MoveUpAsync(draft);
        Assert.Equal("New,A", Names(list));
        Assert.False(draft.RowMessage.HasText);
        Assert.Equal(["new1", "a"], _backend.Profiles.Select(profile => profile["id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Load_RemovesACopyOfARow()
    {
        _backend.Add("a", "A");
        var list = await LoadAsync();
        list.Rows.Add(list.Rows[0]);

        await list.Load();

        Assert.Equal("A", Names(list));
    }

    [Theory]
    [InlineData("https://127.0.0.1:11434/v1", true)]
    [InlineData("http://example.test:11434/v1", true)]
    [InlineData("http://127.0.0.1:8080/v1", true)]
    [InlineData("http://127.0.0.1:11434/other", false)]
    [InlineData("not an address", false)]
    public async Task EditingTheServer_SaysThatTheStoredKeyIsLost(string baseUrl, bool isLost)
    {
        _backend.Add("a", "A")["hasKey"] = true;
        var row = (await LoadAsync()).Rows[0];
        row.ToggleEdit();
        Assert.False(row.LosesKey);
        var announced = new List<string?>();
        row.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        row.EditBaseUrl = baseUrl;

        Assert.Equal(isLost, row.LosesKey);
        Assert.Equal(!isLost, row.ApiKeyHint.StartsWith("Stored"));
        Assert.Contains(nameof(row.LosesKey), announced);
        row.ApiKey = "new-key";
        Assert.False(row.LosesKey);
    }

    [Fact]
    public async Task SavingAnotherServer_ShowsThatTheKeyIsGone()
    {
        _backend.Add("a", "A")["hasKey"] = true;
        var row = (await LoadAsync()).Rows[0];
        row.ToggleEdit();
        row.EditBaseUrl = "http://example.test/v1";

        await row.Save();

        Assert.Equal("Optional for local servers", row.ApiKeyHint);
        Assert.False(row.LosesKey);
        Assert.Contains("key was removed", row.SaveMessage.Text);
    }

    [Fact]
    public async Task Test_OnAnotherServer_ShowsThatTheKeyIsNeededAgain()
    {
        _backend.Add("a", "A")["hasKey"] = true;
        var row = (await LoadAsync()).Rows[0];
        row.ToggleEdit();
        row.EditBaseUrl = "http://example.test/v1";
        _backend.Override = (call, _) => call.EndsWith("/test")
            ? ProviderTestBackend.Ok(new System.Text.Json.Nodes.JsonObject { ["ok"] = false, ["message"] = "Enter the API key again." })
            : null;

        await row.Test();

        Assert.True(row.SaveMessage.IsError);
        Assert.Contains("Enter the API key again.", row.SaveMessage.Text);
        Assert.True(row.LosesKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DamagedList_ShowsTheRepairText_AndNotAnEmptyList(bool wasLoadedBefore)
    {
        const string repair = "The provider list cannot be read. Repair or remove /data/agent-providers.json.";
        var list = Create();
        if (wasLoadedBefore)
        {
            await list.Load();
            Assert.True(list.IsEmpty);
        }

        _backend.Override = (call, _) => call == "GET /api/agent/provider/profiles"
            ? ProviderTestBackend.Failure(HttpStatusCode.InternalServerError, repair)
            : null;
        await list.Load();

        Assert.False(list.IsEmpty);
        Assert.Contains(repair, list.LoadMessage.Text);
        _backend.Override = null;
        await list.Load();
        Assert.True(list.IsEmpty);
    }
}
