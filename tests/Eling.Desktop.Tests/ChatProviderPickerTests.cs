using System.Net;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json.Nodes;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The provider and model of a chat: shown, restored, sent and refused.</summary>
[Collection(UserScopeCollection.Name)]
public sealed class ChatProviderPickerTests : IDisposable
{
    private const string OneChat = """[{"id":"c1","workspace":"/work/a","title":"T","updatedAt":"2026-12-25T00:00:00Z"}]""";

    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"picker-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");
    private readonly ProviderTestBackend _providers = new();
    private readonly ChatTestBackend _backend;

    public ChatProviderPickerTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
        var ollama = _providers.Add("a", "Ollama", model: "qwen3");
        ollama["modelsCached"] = new JsonArray("qwen3", "llama3");
        ollama["contextSizes"] = new JsonObject { ["llama3"] = 131_072 };
        _providers.Add("c", "Claude Code", "claude-code");
        _providers.Add("b", "Gateway", model: "gpt")["modelsCached"] = new JsonArray("my-model");
        _backend = new ChatTestBackend { Providers = _providers, ChatsInA = OneChat };
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        Directory.Delete(_scopeDir, recursive: true);
    }

    private void Store(string? providerId, string? model, string kind = "api", bool missing = false) =>
        _providers.Selections["c1"] = new JsonObject
        {
            ["providerId"] = providerId,
            ["model"] = model,
            ["kind"] = kind,
            ["missing"] = missing,
            ["usedClaudeCode"] = kind == "claude-code"
        };

    private async Task<ChatViewModel> OpenStoredChatAsync()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        vm.SelectedRow = vm.SidebarItems.First(row => row.IsChat);
        await _backend.WaitAsync(() => _providers.Count("GET /api/agent/chats/c1/selection") > 0);
        return vm;
    }

    private static ChatProviderOption Option(ChatViewModel vm, string name) => vm.Picker.Options.First(option => option.Name == name);

    private Task SendAsync(ChatViewModel vm, string text)
    {
        var send = Task.CompletedTask;
        _backend.Click(() =>
        {
            vm.Input = text;
            send = vm.SendCommand.Execute().FirstAsync().ToTask();
        });
        return send;
    }

    [Fact]
    public async Task NewChat_ShowsTheDefault_AndSendsTheChoiceWithTheFirstMessage()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        Assert.Equal("Ollama", vm.Picker.ProviderText);
        Assert.Equal("qwen3", vm.Picker.Model);

        vm.Picker.ChooseProvider(Option(vm, "Gateway"));
        vm.Picker.ChooseModel(vm.Picker.Models.Single(model => model.Name == "my-model"));
        Assert.Equal(0, _providers.Count("PUT"));
        var send = SendAsync(vm, "hi");
        var stream = await _backend.StreamAsync(0);

        var body = Assert.Single(_backend.StreamRequests);
        Assert.Equal("b", body.GetProperty("providerId").GetString());
        Assert.Equal("my-model", body.GetProperty("model").GetString());
        await stream.StartedAsync("n1");
        await stream.DoneAsync("n1", "ok");
        await send;
        var again = SendAsync(vm, "more");
        await (await _backend.StreamAsync(1)).DoneAsync("n1", "ok");
        await again;
        Assert.Equal(System.Text.Json.JsonValueKind.Null, _backend.StreamRequests.Last().GetProperty("providerId").ValueKind);
    }

    private static string Entries(ChatViewModel vm) => string.Join(",", vm.Picker.Models.Select(model => $"{model.Text}{(model.IsSelected ? "*" : "")}"));

    [Fact]
    public async Task Models_AreTheKnownOnes_TheProvidersOwn_AndTheChatsOwn_WithoutDuplicates()
    {
        _providers.Profiles[0]["model"] = "typed-in-settings";
        Store("a", "old-model");
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.Model == "old-model");

        Assert.Equal("llama3,old-model*,qwen3,typed-in-settings", Entries(vm));

        vm.Picker.ChooseModel(vm.Picker.Models.Single(model => model.Name == "qwen3"));
        await _backend.WaitAsync(() => _providers.Count("PUT") == 1);
        Assert.Contains("""PUT /api/agent/chats/c1/selection {"providerId":"a","model":"qwen3"}""", _providers.Requests);
        Assert.Equal("llama3,qwen3*,typed-in-settings", Entries(vm));
    }

    [Fact]
    public async Task ShortNames_ShowTheVersionTheyStandFor()
    {
        var claude = _providers.Profiles.First(profile => (string?)profile["id"] == "c");
        claude["modelsCached"] = new System.Text.Json.Nodes.JsonArray("opus");
        claude["contextSizes"] = new System.Text.Json.Nodes.JsonObject();
        claude["modelLabels"] = new System.Text.Json.Nodes.JsonObject { [""] = "Opus 6", ["opus"] = "Opus 6" };
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        vm.Picker.ChooseProvider(Option(vm, "Claude Code"));
        await vm.Picker.OnModelsOpenedAsync();

        Assert.Equal(0, _providers.Count("POST"));
        Assert.Equal("Default model · Opus 6", vm.Picker.ModelText);
        vm.Picker.ChooseModel(vm.Picker.Models[1]);
        Assert.Equal("opus · Opus 6", vm.Picker.ModelText);
        Assert.Equal(["Opus 6", "Opus 6"], vm.Picker.Models.Select(model => model.Label));
    }

    [Fact]
    public async Task HiddenModels_AreNotOffered_UnlessTheChatUsesThem()
    {
        _providers.Profiles[0]["hiddenModels"] = new System.Text.Json.Nodes.JsonArray("llama3", "qwen3");
        Store("a", "llama3");
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.Model == "llama3");

        // qwen3 is the provider's own model.
        Assert.Equal("llama3*,qwen3", Entries(vm));
        vm.Picker.ChooseModel(vm.Picker.Models[1]);
        Assert.Equal("qwen3*", Entries(vm));
    }

    [Fact]
    public async Task Models_OfAProviderWithoutItsOwn_StartWithTheDefault()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();

        vm.Picker.ChooseProvider(Option(vm, "Claude Code"));

        Assert.Equal("Default model*", Entries(vm));
        Assert.Equal("Default model", vm.Picker.ModelText);
    }

    [Fact]
    public async Task Models_AreLoadedWhenTheListOpens_AndNotBefore()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        await vm.Picker.OnModelsOpenedAsync();
        Assert.Equal(0, _providers.Count("POST"));

        vm.Picker.ChooseProvider(Option(vm, "Claude Code"));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _providers.Delay = call => call.EndsWith("/models") ? gate.Task : Task.CompletedTask;
        var open = vm.Picker.OnModelsOpenedAsync();
        Assert.True(vm.Picker.IsLoadingModels);
        // Another provider is not waiting for this one.
        vm.Picker.ChooseProvider(Option(vm, "Ollama"));
        Assert.False(vm.Picker.IsLoadingModels);
        vm.Picker.ChooseProvider(Option(vm, "Claude Code"));
        gate.SetResult();
        await open;

        Assert.False(vm.Picker.IsLoadingModels);
        Assert.Equal("Default model*,m1,m2", Entries(vm));
        await vm.Picker.OnModelsOpenedAsync();
        Assert.Equal(1, _providers.Count("POST /api/agent/provider/profiles/c/models"));
        await vm.Picker.RefreshModels();
        Assert.Equal(2, _providers.Count("POST /api/agent/provider/profiles/c/models"));
    }

    [Fact]
    public async Task Models_ThatCannotBeLoaded_SayWhy_AndCanBeTriedAgain()
    {
        var vm = _backend.CreateViewModel();
        var asked = 0;
        vm.OpenProvidersRequested += () => asked++;
        await vm.LoadAsync();
        vm.Picker.ChooseProvider(Option(vm, "Claude Code"));
        _providers.Override = (call, _) => call.EndsWith("/models") ? ProviderTestBackend.Failure(HttpStatusCode.BadGateway, "No answer.") : null;

        await vm.Picker.OnModelsOpenedAsync();

        Assert.Contains("No answer.", vm.Picker.ModelsError);
        Assert.False(vm.Picker.CanRefreshModels);
        Assert.Equal("Default model*", Entries(vm));
        vm.Picker.OpenProviders();
        Assert.Equal(1, asked);

        _providers.Override = null;
        await vm.Picker.RefreshModels();
        Assert.False(vm.Picker.HasModelsError);
        Assert.Equal("Default model*,m1,m2", Entries(vm));
    }

    [Fact]
    public async Task StoredChat_CanMoveToAnotherKind_AndShowsWhoContinues()
    {
        Store("b", "special");
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.ProviderText == "Gateway");

        Assert.Equal("special", vm.Picker.Model);

        vm.Picker.ChooseProvider(Option(vm, "Claude Code"));
        await _backend.WaitAsync(() => _providers.Count("PUT") == 1);
        Assert.Contains("""PUT /api/agent/chats/c1/selection {"providerId":"c","model":null}""", _providers.Requests);
        Assert.Equal("Claude Code", vm.Picker.ProviderText);
        Assert.False(vm.Picker.HasNotice);

        var send = SendAsync(vm, "hi");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1", "Continued with Claude Code");
        await stream.DoneAsync("c1", "ok");
        await send;
        Assert.Equal(["hi", "Continued with Claude Code", "ok"], vm.Messages.TakeLast(3).Select(row => row.Text));
        Assert.IsType<ChatNoticeRow>(vm.Messages[^2]);
    }

    [Fact]
    public async Task Choice_Refused_GoesBackAndSaysSo()
    {
        Store("a", "llama3");
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.Model == "llama3");
        _providers.Override = (call, _) => call.StartsWith("PUT") ? ProviderTestBackend.Failure(HttpStatusCode.Conflict, "fixed") : null;

        vm.Picker.ChooseProvider(Option(vm, "Gateway"));
        await _backend.WaitAsync(() => vm.Picker.HasNotice);

        Assert.Equal("Ollama", vm.Picker.ProviderText);
        Assert.Equal("llama3", vm.Picker.Model);
        Assert.Contains("The choice was not saved", vm.Picker.Notice);
    }

    [Fact]
    public async Task Message_WaitsForTheChoiceThatWasJustMade()
    {
        Store("a", null);
        var vm = await OpenStoredChatAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _providers.Delay = call => call.StartsWith("PUT") ? gate.Task : Task.CompletedTask;

        vm.Picker.ChooseProvider(Option(vm, "Gateway"));
        var send = SendAsync(vm, "hi");
        await Task.Delay(100);
        Assert.Empty(_backend.StreamRequests);

        gate.SetResult();
        await (await _backend.StreamAsync(0)).DoneAsync("c1", "ok");
        await send;
    }

    [Fact]
    public async Task Context_ShowsItsSizeAndUse_AndStartsAgainWithAnotherModel()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        Assert.False(vm.Picker.HasContext);
        Assert.Equal(["131k", ""], vm.Picker.Models.Select(model => model.ContextText));

        Store("a", "qwen3");
        var send = SendAsync(vm, "hi");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await stream.ContextAsync(3_910, null, 60, 1_000);
        await _backend.WaitAsync(() => vm.Picker.ContextText == "Context 3.9k");
        await stream.ContextAsync(170_000, 200_000);
        await _backend.WaitAsync(() => vm.Picker.ContextText == "Context 170k / 200k (85%)");
        Assert.True(vm.Picker.IsContextNearlyFull);
        Assert.Equal("200k", vm.Picker.Models[1].ContextText);

        // It belongs to the model that is still answering, not to the one chosen for the next message.
        vm.Picker.ChooseModel(vm.Picker.Models[0]);
        Assert.Equal("Context size 131k", vm.Picker.ContextText);
        await stream.ContextAsync(180_000, 200_000, 60, 2_000);
        await stream.DoneAsync("c1", "ok");
        await send;
        Assert.Equal("Context size 131k", vm.Picker.ContextText);
        Assert.StartsWith("Last answer ", vm.LastTurnText);
        Assert.EndsWith(" · 40 tokens/s", vm.LastTurnText);
    }

    [Fact]
    public async Task Context_OfAStoredChat_IsShownAgain()
    {
        Store("a", "llama3");
        _providers.Selections["c1"]["contextTokens"] = 1_200;
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.ContextText == "Context 1.2k / 131k (0.9%)");
    }

    [Fact]
    public async Task Context_WithAnEstimatedSize_IsMarked()
    {
        _providers.Profiles.First(profile => (string?)profile["id"] == "a")["estimatedContextSizes"] = new System.Text.Json.Nodes.JsonObject { ["qwen3"] = 200_000 };
        Store("a", "qwen3");
        _providers.Selections["c1"]["contextTokens"] = 170_000;
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.ContextText == "Context 170k / ~200k (~85%)");
        Assert.True(vm.Picker.IsContextNearlyFull);
        Assert.Equal("~200k", vm.Picker.Models.Single(model => model.Name == "qwen3").ContextText);
    }

    [Fact]
    public async Task MissingProvider_ApiFallsBack_ClaudeCodeAsks()
    {
        Store("gone", "old-model", missing: true);
        var vm = await OpenStoredChatAsync();
        await _backend.WaitAsync(() => vm.Picker.HasNotice);
        Assert.Equal("Ollama", vm.Picker.ProviderText);
        Assert.Equal("qwen3", vm.Picker.Model);
        Assert.Contains("now uses Ollama", vm.Picker.Notice);

        Store("gone", null, "claude-code", missing: true);
        await vm.LoadAsync();
        await _backend.WaitAsync(() => !vm.Picker.HasProvider);
        Assert.Contains("Choose another one", vm.Picker.Notice);
        Assert.False(vm.Picker.NeedsSettings);

        vm.Picker.ChooseProvider(Option(vm, "Gateway"));
        Assert.Equal("Gateway", vm.Picker.ProviderText);
    }

    [Fact]
    public async Task NoProvider_PointsToSettings()
    {
        _providers.Profiles.Clear();
        var vm = _backend.CreateViewModel();
        var asked = 0;
        vm.OpenProvidersRequested += () => asked++;

        await vm.LoadAsync();

        Assert.True(vm.Picker.NeedsSettings);
        await vm.OpenProvidersCommand.Execute().FirstAsync().ToTask();
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData("no_provider", true)]
    [InlineData("provider_missing", true)]
    [InlineData("claude_not_installed", true)]
    [InlineData("claude_not_signed_in", true)]
    [InlineData("claude_usage_limit", false)]
    [InlineData(null, false)]
    public async Task FailedTurn_OffersSettings_WhenTheyCanFixIt(string? code, bool isOffered)
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        var send = SendAsync(vm, "hi");

        await (await _backend.StreamAsync(0)).FailedAsync("Something is missing.", code);
        await send;

        Assert.Equal(isOffered, vm.CanFixProvider);
        Assert.Contains("Something is missing.", vm.StatusText);
    }

    [Fact]
    public async Task OlderBackend_SaysSo_AndStillSends()
    {
        _backend.Providers = null;
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();

        Assert.False(vm.Picker.IsVisible);
        Assert.Contains("Update Eling on this instance", vm.Picker.Notice);
        var send = SendAsync(vm, "hi");
        await (await _backend.StreamAsync(0)).DoneAsync("n1", "ok");
        await send;
        Assert.False(vm.HasRetry);
    }

    [Fact]
    public async Task DefaultApprovalMode_AppliesToUntouchedNewChats()
    {
        var settings = new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance);
        var vm = _backend.CreateViewModel(settings);
        await vm.LoadAsync();
        Assert.False(vm.IsAutoApproval);

        settings.SetAutoApprovalForNewChats(true);
        await vm.LoadAsync();
        Assert.True(vm.IsAutoApproval);

        await vm.AskApprovalCommand.Execute().FirstAsync().ToTask();
        await vm.LoadAsync();
        Assert.False(vm.IsAutoApproval);

        vm.SelectedRow = vm.SidebarItems.First(row => row.IsChat);
        Assert.False(vm.IsAutoApproval);
        vm.StartChatIn(ChatTestBackend.WorkspaceA);
        Assert.True(vm.IsAutoApproval);
    }

    [Theory]
    [InlineData("claude-code", true, true)]
    [InlineData("claude-code", false, true)]
    [InlineData("api", true, false)]
    [InlineData("api", false, false)]
    public async Task DeleteQuestion_SaysWhatClaudeCodeKeeps(string kind, bool isOpen, bool isNoted)
    {
        Store(kind == "api" ? "a" : "c", null, kind);
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        var row = vm.SidebarItems.First(candidate => candidate.IsChat);
        if (isOpen)
        {
            vm.SelectedRow = row;
            await _backend.WaitAsync(() => vm.Picker.ProviderText == (kind == "api" ? "Ollama" : "Claude Code"));
        }

        await vm.PromptDeleteChatCommand.Execute(row).FirstAsync().ToTask();
        await _backend.WaitAsync(() => !vm.DeletePromptText.Contains("If it uses"));

        Assert.Equal(isNoted, vm.DeletePromptText.Contains("Claude Code keeps its own copy of the conversation"));
    }

    [Fact]
    public async Task DeleteQuestion_WhileTheKindIsUnknown_DoesNotHideTheCopy()
    {
        Store("c", null, "claude-code");
        _providers.Override = (call, _) => call.EndsWith("/selection")
            ? ProviderTestBackend.Failure(HttpStatusCode.InternalServerError, "broken")
            : null;
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();

        await vm.PromptDeleteChatCommand.Execute(vm.SidebarItems.First(row => row.IsChat)).FirstAsync().ToTask();
        await _backend.WaitAsync(() => _providers.Count("GET /api/agent/chats/c1/selection") > 0);

        Assert.Contains("If it uses Claude Code, Claude Code keeps its own copy", vm.DeletePromptText);
    }

    [Fact]
    public async Task DamagedProviderList_ShowsTheRepairText_InTheChatHeader()
    {
        _providers.Profiles.Clear();
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        _providers.Override = (call, _) => call.EndsWith("/profiles")
            ? ProviderTestBackend.Failure(HttpStatusCode.InternalServerError, "Repair or remove the file.")
            : null;

        await vm.LoadAsync();

        Assert.Contains("Repair or remove the file.", vm.Picker.Notice);
    }
}
