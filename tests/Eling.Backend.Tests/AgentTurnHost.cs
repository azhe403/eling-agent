using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Tools;
using Eling.Backend.Mcp;
using Eling.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

/// <summary>
/// The production tools and workspace binding in a backend launched in <see cref="BackendRoot"/>, with
/// a scripted provider. Overrides process-wide variables, so its tests join <see cref="ElingDataDirCollection"/>.
/// </summary>
internal sealed class AgentTurnHost : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "eling-turn-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Dictionary<string, string?> _previousVariables = [];
    private readonly ServiceProvider _provider;

    public AgentTurnHost()
    {
        BackendRoot = CreateDirectory("backend");
        Override("ELING_DATA_DIR", Path.Combine(_tempDir, "data"));
        Override(SkillCatalogPaths.SkillsDirEnvironmentVariable, Path.Combine(_tempDir, "agents"));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddElingCoreServices(new ScopeChain(BackendRoot, []), UserScope.Resolve(Path.Combine(_tempDir, "user")));
        services.AddElingAgentTools();
        services.AddSingleton<IChatGateway>(Gateway);
        services.AddSingleton(new ProviderStore(Path.Combine(_tempDir, "provider"), NullLogger<ProviderStore>.Instance));
        services.AddSingleton(Chats = new BackendChatStore(Path.Combine(_tempDir, "chats"), NullLogger<BackendChatStore>.Instance));
        services.AddSingleton(Approvals);
        services.AddSingleton<AgentTurnGate>();
        services.AddScoped<AgentTurnService>();
        _provider = services.BuildServiceProvider();
    }

    public string BackendRoot { get; }

    public AgentScriptedGateway Gateway { get; } = new();

    public BackendChatStore Chats { get; }

    public AgentApprovalBroker Approvals { get; } = new();

    public IServiceProvider Services => _provider;

    public string CreateDirectory(string name) => Directory.CreateDirectory(Path.Combine(_tempDir, name)).FullName;

    /// <summary>Runs a streamed turn in its own scope, like one HTTP request.</summary>
    public async Task<TurnRun> RunAsync(
        string workspace,
        string message,
        string? chatId = null,
        ApprovalMode mode = ApprovalMode.Auto,
        Func<TurnStreamEvent, Task>? onEvent = null,
        CancellationToken ct = default,
        bool isRetry = false)
    {
        using var scope = _provider.CreateScope();
        var events = new List<TurnStreamEvent>();
        var response = await scope.ServiceProvider.GetRequiredService<AgentTurnService>().RunTurnAsync(
            workspace,
            chatId,
            message,
            ct,
            async ev =>
            {
                events.Add(ev);
                await (onEvent?.Invoke(ev) ?? Task.CompletedTask);
            },
            mode,
            isRetry);
        return new TurnRun(response, events);
    }

    public void Dispose()
    {
        _provider.Dispose();
        foreach (var variable in _previousVariables)
        {
            Environment.SetEnvironmentVariable(variable.Key, variable.Value);
        }

        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    private void Override(string variable, string value)
    {
        _previousVariables[variable] = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, value);
    }

    internal sealed record TurnRun(
        Eling.Backend.Dtos.TurnResponse Response,
        List<TurnStreamEvent> Events);
}
