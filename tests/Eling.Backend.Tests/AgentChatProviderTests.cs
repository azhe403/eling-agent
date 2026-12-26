using Eling.Backend.Agent.Infrastructure.Ai;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

/// <summary>Which provider and model a chat uses, turn by turn.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentChatProviderTests : IDisposable
{
    private const string Key = "sk-chat-secret-1234";

    private readonly AgentTurnHost _host = new();
    private readonly string _workspace;
    private readonly ProviderProfile _first;
    private readonly ProviderProfile _second;

    public AgentChatProviderTests()
    {
        _workspace = _host.CreateDirectory("workspace");
        _first = _host.Providers.GetList().Profiles[0];
        _second = _host.Providers.Create(new CreateProviderProfileRequest("Second", "api", "http://second.test/v1", "model-2", Key));
    }

    private SingleShotRequest LastRequest => _host.Gateway.Requests[^1];

    [Fact]
    public async Task AChat_RemembersItsProviderAndModel_WhenTheDefaultChanges()
    {
        var chatId = (await _host.RunAsync(_workspace, "one")).Response.ChatId;
        Assert.Equal("model-1", LastRequest.Model);

        _host.Providers.Reorder([_second.Id.Value, _first.Id.Value]);
        await _host.RunAsync(_workspace, "two", chatId);
        Assert.Equal("model-1", LastRequest.Model);
        Assert.Equal("http://provider.test/v1", LastRequest.Provider!.BaseUrl);

        await _host.RunAsync(_workspace, "new chat");
        Assert.Equal("model-2", LastRequest.Model);
        Assert.Equal("http://second.test/v1", LastRequest.Provider!.BaseUrl);
        Assert.Equal(Key, LastRequest.Provider.ApiKey);
    }

    [Fact]
    public async Task AChoiceSentWithAMessage_Sticks_AndIsStoredAsPlainText()
    {
        var chatId = (await _host.RunAsync(_workspace, "one", providerId: _second.Id.Value, model: "special")).Response.ChatId;
        Assert.Equal("special", LastRequest.Model);
        await _host.RunAsync(_workspace, "two", chatId);
        Assert.Equal("special", LastRequest.Model);
        Assert.Equal("http://second.test/v1", LastRequest.Provider!.BaseUrl);

        var file = File.ReadAllText(_host.Chats.Get(chatId)!.StoredPath!);
        Assert.Contains($"\"providerId\": \"{_second.Id}\"", file);
        Assert.Contains("\"providerKind\": \"api\"", file);
        Assert.DoesNotContain(Key, file);

        // Another provider brings its own model; an empty model goes back to the one of the provider.
        await _host.RunAsync(_workspace, "three", chatId, providerId: _first.Id.Value);
        Assert.Equal("model-1", LastRequest.Model);
        await _host.RunAsync(_workspace, "four", chatId, model: "other");
        Assert.Equal("other", LastRequest.Model);
        await _host.RunAsync(_workspace, "five", chatId, model: "");
        Assert.Equal("model-1", LastRequest.Model);
    }

    [Fact]
    public async Task ParallelChats_EachUseTheirOwnProvider_AlsoWhenSettingsChangeMeanwhile()
    {
        var bothRunning = new CountdownEvent(2);
        _host.Gateway.OnStream = (request, _) => Wait(request, bothRunning, _host.Providers);

        var one = _host.RunAsync(_workspace, "one", providerId: _first.Id.Value);
        var two = _host.RunAsync(_workspace, "two", providerId: _second.Id.Value);
        await Task.WhenAll(one, two);

        Assert.Equal("http://provider.test/v1 model-1", (await one).Response.Assistant);
        Assert.Equal("http://second.test/v1 model-2", (await two).Response.Assistant);
    }

    [Fact]
    public async Task ARemovedOrDisabledProvider_FallsBack_AndTheChoiceStaysStored()
    {
        var chatId = (await _host.RunAsync(_workspace, "one", providerId: _second.Id.Value, model: "special")).Response.ChatId;
        _host.Providers.Update(_second.Id, new UpdateProviderProfileRequest(Enabled: false));

        // The client repeats the stored choice with every message.
        await _host.RunAsync(_workspace, "two", chatId, providerId: _second.Id.Value, model: "special");
        Assert.Equal("model-1", LastRequest.Model);
        Assert.Equal("http://provider.test/v1", LastRequest.Provider!.BaseUrl);
        var selection = Describe(chatId);
        Assert.Equal(_second.Id.Value, selection.ProviderId);
        Assert.Equal("api", selection.Kind);
        Assert.True(selection.Missing);

        _host.Providers.Update(_second.Id, new UpdateProviderProfileRequest(Enabled: true));
        await _host.RunAsync(_workspace, "three", chatId);
        Assert.Equal("special", LastRequest.Model);

        _host.Providers.Delete(_second.Id);
        _host.Providers.Delete(_first.Id);
        await AssertFailsAsync("provider_missing", "four", chatId);
    }

    [Fact]
    public async Task WithoutAProvider_TheTurnFailsWithACode_AndLeavesNoEmptyChat()
    {
        await AssertFailsAsync("provider_missing", "hi", providerId: "01jz0000000000000000000000");
        _host.Providers.Update(_second.Id, new UpdateProviderProfileRequest(Enabled: false));
        await AssertFailsAsync("provider_missing", "hi", providerId: _second.Id.Value);
        _host.Providers.Delete(_first.Id);
        await AssertFailsAsync("no_provider", "hi");
        _host.Providers.Create(new CreateProviderProfileRequest("No address"));
        await AssertFailsAsync("no_provider", "hi");

        Assert.Empty(_host.Chats.List(_workspace));
        Assert.Empty(_host.Gateway.Requests);
    }

    [Fact]
    public async Task AClaudeCodeTurn_FailsClearly_AndNeverReachesAnApiProvider()
    {
        var claude = CreateClaude();
        var error = await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync(_workspace, "hi", providerId: claude.Id.Value));
        Assert.Equal("claude_not_installed", error.Code);

        var chatId = Assert.Single(_host.Chats.List(_workspace)).Id;
        Assert.Equal("claude-code", Describe(chatId).Kind);
        var locked = await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync(_workspace, "hi", chatId, providerId: _first.Id.Value));
        Assert.Contains("Start a new chat", locked.Message);

        // It asks the user instead of falling back, also while the kind is switched off.
        _host.Providers.SetClaudeCodeEnabled(false);
        await AssertFailsAsync("provider_missing", "hi", chatId);
        Assert.True(Describe(chatId).Missing);
        Assert.Empty(_host.Gateway.Requests);
    }

    [Fact]
    public async Task Select_ChecksTheProvider_AndTheKindOnlyAfterTheFirstMessage()
    {
        var claude = CreateClaude();
        var fresh = _host.Chats.GetOrCreate(_workspace, null).Id;
        var initial = Describe(fresh);
        Assert.Equal(_first.Id.Value, initial.ProviderId);
        Assert.Equal("model-1", initial.Model);
        Assert.False(initial.Locked);
        Assert.Equal("claude-code", Select(fresh, claude.Id.Value, "opus").Kind);
        Assert.Equal("opus", Describe(fresh).Model);
        Assert.Equal("model-2", Select(fresh, _second.Id.Value, null).Model);
        Assert.Equal(_first.Id.Value, Select(fresh, null, null).ProviderId);

        var used = (await _host.RunAsync(_workspace, "one")).Response.ChatId;
        Assert.True(Select(used, _second.Id.Value, "x").Locked);
        Assert.True(Assert.Throws<ProviderRequestException>(() => Select(used, claude.Id.Value, null)).IsConflict);
        Assert.False(Assert.Throws<ProviderRequestException>(() => Select(used, "nope", null)).IsConflict);
        Assert.Equal(_second.Id.Value, Describe(used).ProviderId);
        await _host.RunAsync(_workspace, "two", used);
        Assert.Equal("x", LastRequest.Model);
    }

    [Fact]
    public async Task AChoiceMadeWhileATurnRuns_IsNotUndoneByThatTurn()
    {
        var run = await _host.RunAsync(_workspace, "one", onEvent: ev =>
        {
            if (ev is TurnTextDelta)
            {
                Select(_host.Chats.List(_workspace)[0].Id, _second.Id.Value, "picked");
            }

            return Task.CompletedTask;
        });

        var selection = Describe(run.Response.ChatId);
        Assert.Equal(_second.Id.Value, selection.ProviderId);
        Assert.Equal("picked", selection.Model);
        Assert.Equal(2, _host.Chats.Get(run.Response.ChatId)!.Messages.Count);
    }

    [Fact]
    public async Task AChatFromAnOlderVersion_StaysOnAnApiProvider()
    {
        var chat = _host.Chats.GetOrCreate(_workspace, null);
        _host.Chats.Append(chat, new AgentMessage(AgentRole.User, "old"));
        var json = File.ReadAllText(chat.StoredPath!);
        File.WriteAllText(chat.StoredPath!, json.Replace("\"providerId\": null", "\"providerId\": \"damaged\""));
        Assert.Contains("damaged", File.ReadAllText(chat.StoredPath!));
        var claude = CreateClaude();
        _host.Providers.Reorder([claude.Id.Value, _second.Id.Value, _first.Id.Value]);

        Assert.Equal("api", Describe(chat.Id).Kind);
        await _host.RunAsync(_workspace, "new", chat.Id);
        Assert.Equal("model-2", LastRequest.Model);
        Assert.Equal(_second.Id.Value, Describe(chat.Id).ProviderId);
    }

    [Fact]
    public async Task TheGateway_RemovesAKeyThatTheProviderRepeats()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var stub = builder.Build();
        stub.MapFallback(() => Results.Json(new { error = new { message = $"Incorrect API key provided: {Key}", type = "auth" } }, statusCode: 401));
        await stub.StartAsync();
        var gateway = new MeaiChatGateway(NullLogger<MeaiChatGateway>.Instance);
        var request = new SingleShotRequest(
            "m",
            [new AgentMessage(AgentRole.User, "hi")],
            [],
            Provider: new ProviderEndpoint(stub.Urls.First(), Key));

        var single = await Assert.ThrowsAnyAsync<Exception>(() => gateway.CompleteAsync(request, CancellationToken.None));
        var streamed = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await foreach (var _ in gateway.CompleteStreamingAsync(request, CancellationToken.None))
            {
            }
        });

        Assert.All([single, streamed], ex =>
        {
            Assert.DoesNotContain(Key, ex.ToString());
            Assert.Contains("***", ex.Message);
        });
        Assert.DoesNotContain(Key, request.ToString());
    }

    public void Dispose() => _host.Dispose();

    private static async IAsyncEnumerable<ChatStreamEvent> Wait(SingleShotRequest request, CountdownEvent bothRunning, ProviderStore providers)
    {
        await Task.Yield();
        bothRunning.Signal();
        Assert.True(await Task.Run(() => bothRunning.Wait(TimeSpan.FromSeconds(20))));
        providers.Update("http://changed.test/v1", "changed", null);
        yield return new ChatTextDelta($"{request.Provider!.BaseUrl} {request.Model}");
    }

    private ProviderProfile CreateClaude()
    {
        _host.Providers.SetClaudeCodeEnabled(true);
        return _host.Providers.Create(new CreateProviderProfileRequest("Claude", "claude-code"));
    }

    private ChatSelectionView Describe(string chatId) =>
        ChatProviderResolver.Describe(_host.Providers.GetList(), _host.Chats.Get(chatId)!);

    private ChatSelectionView Select(string chatId, string? providerId, string? model)
    {
        var list = _host.Providers.GetList();
        return ChatProviderResolver.Describe(list, _host.Chats.ChangeSelection(chatId, chat => ChatProviderResolver.Select(list, chat, providerId, model))!);
    }

    private async Task AssertFailsAsync(string code, string message, string? chatId = null, string? providerId = null)
    {
        var error = await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync(_workspace, message, chatId, providerId: providerId));
        Assert.Equal(code, error.Code);
    }
}
