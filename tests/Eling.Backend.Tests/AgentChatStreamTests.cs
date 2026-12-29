using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Tools;
using Eling.Backend.FileSystem;
using Eling.Core.FileSystem;
using Eling.Core.Scope;
using Eling.Core.Memory;
using Eling.Core.Memory.Serialization;
using Eling.Core.Recall;
using Eling.Core.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

public class AgentChatStreamTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _workspace;

    public AgentChatStreamTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "eling-stream-" + Guid.NewGuid().ToString("N")[..8]);
        _workspace = Path.Combine(_tempDir, "ws");
        Directory.CreateDirectory(_workspace);
    }

    [Fact]
    public async Task StreamedTurn_EmitsStartedDeltaToolDone_InOrder()
    {
        File.WriteAllText(Path.Combine(_workspace, "a.txt"), "abc");
        var harness = CreateHarness();
        Attach(harness.Registry, _workspace);
        harness.Gateway.Enqueue(
            [new ChatTextDelta("he"), new ChatTextDelta("llo"), new ChatToolRequest(new ToolCallRequest("t1", "file_read", """{"path":"a.txt"}"""))]);
        harness.Gateway.Enqueue([new ChatTextDelta("says abc")]);

        var events = new List<TurnStreamEvent>();
        var response = await harness.Turns.RunTurnAsync(_workspace, null, "read a", CancellationToken.None, ev =>
        {
            events.Add(ev);
            return Task.CompletedTask;
        });

        Assert.Equal("says abc", response.Assistant);
        var kinds = events.Select(e => e switch
        {
            TurnStarted => "started",
            TurnTextDelta => "delta",
            TurnToolCall => "tool",
            TurnToolResult => "result",
            TurnDone => "done",
            _ => "other"
        }).ToList();
        Assert.Equal(["started", "delta", "delta", "tool", "result", "delta", "done"], kinds);
        var tool = events.OfType<TurnToolCall>().Single();
        Assert.Equal("file_read", tool.Call.Name);
        var result = events.OfType<TurnToolResult>().Single();
        Assert.Equal("file_read", result.ToolName);
        Assert.Contains("tool not available", result.Output);
    }

    [Fact]
    public async Task StreamedTurn_StopsAfterOneHundredCalls_AndAnswers()
    {
        var harness = CreateHarness();
        Attach(harness.Registry, _workspace);
        for (var i = 0; i < AgentTurnService.MaxToolCalls; i++)
        {
            harness.Gateway.Enqueue([new ChatToolRequest(new ToolCallRequest($"t{i}", "directory_list", """{"path":""}"""))]);
        }

        harness.Gateway.Enqueue([new ChatTextDelta("here is what I found")]);

        var toolEvents = 0;
        var response = await harness.Turns.RunTurnAsync(_workspace, null, "list", CancellationToken.None, ev =>
        {
            if (ev is TurnToolCall) toolEvents++;
            return Task.CompletedTask;
        });

        Assert.Equal(100, toolEvents);
        Assert.Equal(100, response.ToolCalls.Count);
        Assert.Equal("here is what I found", response.Assistant);
    }

    [Fact]
    public async Task StreamedTurn_FallsBackToSingleShot_WhenStreamingThrows()
    {
        var harness = CreateHarness();
        Attach(harness.Registry, _workspace);
        harness.Gateway.ThrowOnStream = true;
        harness.Gateway.NonStreamResult = new SingleShotResult("fallback-hi", []);

        var events = new List<TurnStreamEvent>();
        var response = await harness.Turns.RunTurnAsync(_workspace, null, "hello", CancellationToken.None, ev =>
        {
            events.Add(ev);
            return Task.CompletedTask;
        });

        Assert.Equal("fallback-hi", response.Assistant);
        Assert.Contains(events, e => e is TurnTextDelta d && d.Delta == "fallback-hi");
        Assert.Contains(events, e => e is TurnDone);
    }

    [Fact]
    public async Task SavedPattern_IsOfferedOnTheCall_AndTheNextMatchingCallIsNotAsked()
    {
        var store = new AllowRuleStore(Path.Combine(_tempDir, "rules"), NullLogger<AllowRuleStore>.Instance);
        var broker = new AgentApprovalBroker(new CommandAllowRules(store));
        var shell = new ShellAgentTool(new FileSystemService(_workspace), NullLogger<ShellAgentTool>.Instance);
        var harness = CreateHarness([shell], broker);
        Attach(harness.Registry, _workspace);
        harness.Gateway.Enqueue([new ChatToolRequest(new ToolCallRequest("t1", "shell", """{"command":"git status --short"}"""))]);
        harness.Gateway.Enqueue([new ChatTextDelta("one")]);
        harness.Gateway.Enqueue([new ChatToolRequest(new ToolCallRequest("t2", "shell", """{"command":"git status"}"""))]);
        harness.Gateway.Enqueue([new ChatTextDelta("two")]);
        var asked = new List<TurnApprovalRequested>();
        var ran = 0;
        var chatId = "";
        Task OnEvent(TurnStreamEvent ev)
        {
            if (ev is TurnStarted started) chatId = started.ChatId;
            if (ev is TurnToolResult) ran++;
            if (ev is TurnApprovalRequested approval)
            {
                asked.Add(approval);
                Assert.Equal(PatternSaveResult.Saved, broker.AllowAndSave(chatId, approval.ApprovalId, approval.Patterns!.Suggestions));
            }

            return Task.CompletedTask;
        }

        var first = await harness.Turns.RunTurnAsync(_workspace, null, "go", CancellationToken.None, OnEvent);
        await harness.Turns.RunTurnAsync(_workspace, first.ChatId, "again", CancellationToken.None, OnEvent);

        Assert.Equal(["git status *"], Assert.Single(asked).Patterns!.Suggestions);
        Assert.Equal(2, ran);
    }

    private Harness CreateHarness(IReadOnlyList<IAgentTool>? agentTools = null, AgentApprovalBroker? broker = null)
    {
        var dataDir = Path.Combine(_tempDir, "data-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dataDir);

        var registry = new JsonWorkspaceRegistry(Path.Combine(dataDir, "ws.json"), NullLogger<JsonWorkspaceRegistry>.Instance);
        var files = new BackendFileTools(NullLogger<BackendFileTools>.Instance);
        var memory = new StubMemoryService();
        var provider = new ProviderStore(dataDir, NullLogger<ProviderStore>.Instance);
        provider.Update("http://provider.test/v1", "m1", null);
        var chats = new BackendChatStore(Path.Combine(dataDir, "chats"), NullLogger<BackendChatStore>.Instance);
        var gateway = new FakeStreamingGateway();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFileSystemService>(new FileSystemService(_workspace));
        services.AddScoped<IMemoryService>(_ => memory);
        services.AddScoped<IScopedMemoryService>(_ => new ScopedMemoryService(memory, memory, new MemoryScopePolicy(), new MemoryMerger(), _workspace));
        services.AddScoped<IIntentionStorage>(_ => new FileSystemIntentionStorage(_workspace));
        services.AddScoped<IRecallService, RecallService>();
        var sp = services.BuildServiceProvider();

        var recall = sp.GetRequiredService<IRecallService>();

        var tools = agentTools ?? [];
        var turns = new AgentTurnService(
            gateway,
            tools,
            chats,
            provider,
            new AgentStubWorkspaceFactory(recall, memory),
            broker ?? new AgentApprovalBroker(),
            new AgentTurnGate(),
            new AgentNoClaudeEngine(),
            NullLogger<AgentTurnService>.Instance);
        return new Harness(registry, turns, gateway);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    private sealed record Harness(
        IWorkspacesRegistry Registry,
        AgentTurnService Turns,
        FakeStreamingGateway Gateway);

    private static void Attach(IWorkspacesRegistry registry, string root)
    {
        var now = DateTimeOffset.UtcNow;
        registry.Record(new RegisteredWorkspace(
            WorkspaceId: string.Empty,
            WorkspaceRoot: root,
            HeadScopeRoot: root,
            CodebaseEnabled: false,
            FirstSeenAt: now,
            LastSeenAt: now));
    }

    private sealed class FakeStreamingGateway : IChatGateway
    {
        private readonly Queue<IReadOnlyList<ChatStreamEvent>> _script = [];

        public bool ThrowOnStream { get; set; }

        public SingleShotResult NonStreamResult { get; set; } = new SingleShotResult("done", []);

        public void Enqueue(IReadOnlyList<ChatStreamEvent> events) => _script.Enqueue(events);

        public Task<SingleShotResult> CompleteAsync(SingleShotRequest request, CancellationToken ct) =>
            Task.FromResult(NonStreamResult);

        public async IAsyncEnumerable<ChatStreamEvent> CompleteStreamingAsync(
            SingleShotRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            if (ThrowOnStream)
            {
                await Task.Yield();
                throw new System.IO.IOException("simulated broken stream");
            }

            var events = _script.Count == 0
                ? (IReadOnlyList<ChatStreamEvent>)[new ChatTextDelta("done")]
                : _script.Dequeue();
            foreach (var ev in events)
            {
                yield return ev;
                await Task.Yield();
            }
        }
    }

    private sealed class StubMemoryService : IMemoryService
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Memory> _items = new();

        public Task<MemorySaveResult> SaveAsync(Memory memory)
        {
            _items[memory.Id.Value] = memory;
            return Task.FromResult(new MemorySaveResult(memory, SaveAction.Created));
        }

        public Task<Memory?> GetByIdAsync(MemoryId id) =>
            Task.FromResult(_items.TryGetValue(id.Value, out var memory) ? memory : null);

        public Task<Memory?> UpdateAsync(MemoryId id, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null) =>
            Task.FromResult<Memory?>(null);

        public Task<bool> DeleteAsync(MemoryId id) => Task.FromResult(_items.TryRemove(id.Value, out _));

        public Task<IReadOnlyCollection<Memory>> ListAllAsync() =>
            Task.FromResult<IReadOnlyCollection<Memory>>(_items.Values.ToList());

        public Task<IReadOnlyCollection<MemorySearchResult>> SearchAsync(string query) =>
            Task.FromResult<IReadOnlyCollection<MemorySearchResult>>(
                _items.Values.Select(m => new MemorySearchResult(m.Id, 1.0)).ToList());

        public Task RebuildIndexAsync() => Task.CompletedTask;
    }
}
