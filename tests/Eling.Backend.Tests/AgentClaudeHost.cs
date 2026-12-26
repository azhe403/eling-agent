using System.Diagnostics;
using System.Net;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Dtos;
using Eling.Backend.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Tests;

/// <summary>Chats with the stub program, and the real permission endpoint on a real local port.</summary>
internal sealed class AgentClaudeHost : IAsyncDisposable
{
    private readonly WebApplication _webApplication;
    private readonly ProviderProfile _claudeProfile;

    private AgentClaudeHost(WebApplication webApplication, AgentTurnHost turns)
    {
        _webApplication = webApplication;
        Turns = turns;
        Workspace = turns.CreateDirectory("workspace");
        Stub = new AgentClaudeStub(turns.CreateDirectory("stub"));
        turns.Providers.SetClaudeCodeEnabled(true);
        _claudeProfile = turns.Providers.Create(new CreateProviderProfileRequest("Claude", "claude-code", ProgramPath: Stub.ProgramPath));
        turns.ClaudeAddress.OnFind = new ClaudePermissionAddress(webApplication.Services).Find;
    }

    public AgentTurnHost Turns { get; }

    public AgentClaudeStub Stub { get; }

    public string Workspace { get; }

    public Uri Address => Turns.ClaudeAddress.Find()!;

    public static async Task<AgentClaudeHost> StartAsync()
    {
        var turns = new AgentTurnHost();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders().AddProvider(turns.Logs);
        builder.Services.AddSingleton(turns.Services.GetRequiredService<ClaudePermissionRegistry>());
        var app = builder.Build();
        app.MapClaudePermissionEndpoints();
        await app.StartAsync();
        return new AgentClaudeHost(app, turns);
    }

    public Task<AgentTurnHost.TurnRun> RunAsync(
        string message,
        string? chatId = null,
        ApprovalMode mode = ApprovalMode.Ask,
        Func<TurnStreamEvent, Task>? onEvent = null,
        CancellationToken ct = default,
        bool isRetry = false,
        string? model = null) =>
        Turns.RunAsync(Workspace, message, chatId, mode, onEvent, ct, isRetry, _claudeProfile.Id.Value, model);

    /// <summary>Like a request without a stream, which cannot show a question.</summary>
    public async Task RunWithoutListenerAsync(string message)
    {
        using var scope = Turns.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AgentTurnService>().SendAsync(Workspace, null, message, CancellationToken.None, providerId: _claudeProfile.Id.Value);
    }

    /// <summary>Answers every approval with the same decision.</summary>
    public Func<TurnStreamEvent, Task> Answer(ApprovalDecision decision, string? note = null)
    {
        var chatId = string.Empty;
        return ev =>
        {
            if (ev is TurnStarted started)
            {
                chatId = started.ChatId;
            }
            else if (ev is TurnApprovalRequested request)
            {
                Assert.True(Turns.Approvals.TryResolve(chatId, request.ApprovalId, new ApprovalAnswer(decision, note)));
            }

            return Task.CompletedTask;
        };
    }

    public ChatRecord OnlyChat() => Turns.Chats.Get(Assert.Single(Turns.Chats.List(Workspace)).Id)!;

    /// <summary>All files of the turns, which must be gone after each of them.</summary>
    public string[] TurnFiles() =>
        [.. Directory.GetFileSystemEntries(Turns.ClaudeDataDirectory, "*", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) != "claude-turns")];

    public static bool IsAlive(string pid)
    {
        try
        {
            using var process = Process.GetProcessById(int.Parse(pid));
            return !process.HasExited;
        }
        catch (ArgumentException ex)
        {
            TestLogs.Log("process has ended", ex);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _webApplication.DisposeAsync();
        Turns.Dispose();
    }
}
