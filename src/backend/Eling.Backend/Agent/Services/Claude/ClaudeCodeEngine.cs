using System.Diagnostics;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Ports;
using Microsoft.Extensions.Hosting;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Runs one <c>claude</c> process for each turn. The chat's Claude Code session holds the earlier
/// messages, so only the new one is sent, with those that another provider answered meanwhile.
/// </summary>
public sealed class ClaudeCodeEngine(
    ClaudeCodeLocator locator,
    IClaudeTurnRunner runner,
    BackendChatStore chats,
    ProviderStore providers,
    AgentApprovalBroker approvals,
    ClaudePermissionRegistry permissionRegistry,
    IClaudePermissionAddress permissionAddress,
    ClaudeTurnFileStore fileStore,
    ClaudeCodeStatusReader status,
    ILogger<ClaudeCodeEngine> logger,
    IHostApplicationLifetime? lifetime = null) : IClaudeCodeEngine
{
    private const string LostSessionNotice =
        "Claude Code no longer has its session of this chat, so Eling sent it the earlier messages again. Details can be missing.";

    public async Task<string> RunAsync(AgentTurn turn, AgentWorkspace workspace, string message, bool isContinuation, CancellationToken ct)
    {
        var chat = turn.Chat;
        if (chat.ClaudeSession is { InterruptionNote: null } session && ClaudeInterruption.FindUnanswered(chat) is { } note)
        {
            chats.SaveClaudeSession(chat, session with { InterruptionNote = note });
        }

        if (lifetime?.ApplicationStopping is { IsCancellationRequested: true })
        {
            throw new AgentTurnException("Eling is closing. Try again when it runs again.");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime?.ApplicationStopping ?? CancellationToken.None);
        var recorder = new ClaudeTurnRecorder(turn, chats);
        try
        {
            var finalMessage = await RunSessionAsync(turn, workspace, recorder, message, isContinuation, stop.Token);
            return await recorder.CompleteAsync(finalMessage);
        }
        catch (OperationCanceledException ex) when (stop.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new AgentTurnException($"Eling was closed while Claude Code was working ({ex.GetType().Name}).");
        }
        finally
        {
            await recorder.AbortAsync(isStopped: stop.IsCancellationRequested);
            if (recorder.InterruptedTools is { Count: > 0 } tools && chat.ClaudeSession is { } current)
            {
                chats.SaveClaudeSession(chat, current with { InterruptionNote = ClaudeInterruption.Describe(tools, isStopped: ct.IsCancellationRequested) });
            }
        }
    }

    private async Task<string> RunSessionAsync(
        AgentTurn turn,
        AgentWorkspace workspace,
        ClaudeTurnRecorder recorder,
        string message,
        bool isContinuation,
        CancellationToken ct)
    {
        var chat = turn.Chat;
        if (turn.Provider.Model is { Length: > 0 } model && !ClaudeArguments.IsModel(model))
        {
            throw new AgentTurnException("This is not a model name Claude Code can use. Choose another one.");
        }

        // Kept on the chat and saved with its next message, so later turns have it too.
        if (string.IsNullOrEmpty(chat.RecalledContext))
        {
            chat.RecalledContext = await AutoRecallContext.BuildAsync(workspace, message, logger, ct);
        }

        var systemPrompt = await ClaudeSystemPrompt.BuildAsync(chat.Workspace, chat.RecalledContext, logger, ct);
        var session = chat.ClaudeSession is { } stored && ClaudeArguments.IsSessionId(stored.Id) ? stored : null;
        var prompt = ClaudeInterruption.AddTo(ClaudeHandoff.BuildPrompt(chat, session, message, isContinuation), session?.InterruptionNote);
        var state = new ClaudeRunState { MissingFrom = ClaudeHandoff.FindStart(chat, session) };
        var exit = await RunProcessAsync(turn, recorder, state, systemPrompt, session?.Id, prompt, ct);
        if (session is not null && !state.HasAnswer && IsSessionLost(exit, state))
        {
            logger.LogInformation("The Claude Code session of chat {Id} is gone; a new one is started", chat.Id);
            chats.SaveClaudeSession(chat, null);
            // Before the notice, which can become part of the chat.
            prompt = ClaudeInterruption.AddTo(ClaudeHandoff.BuildPrompt(chat, session: null, message, isContinuation), session.InterruptionNote);
            state = new ClaudeRunState { MissingFrom = ClaudeHandoff.FindStart(chat, session: null) };
            // A session that never answered had nothing to lose.
            if (chat.Messages.Any(earlier => earlier.Role == AgentRole.Assistant))
            {
                await recorder.AddNoticeAsync(LostSessionNotice);
            }

            exit = await RunProcessAsync(turn, recorder, state, systemPrompt, sessionId: null, prompt, ct);
        }

        if (state.Result is { IsError: false } result)
        {
            return result.Text;
        }

        logger.LogWarning(
            "Claude Code run failed: exitCode={ExitCode}, hasResult={HasResult}, apiStatus={ApiStatus}",
            exit.ExitCode,
            state.Result is not null,
            state.Result?.ApiStatus);
        throw await DescribeFailureAsync(turn, exit, state, ct);
    }

    private async Task<ClaudeTurnExit> RunProcessAsync(
        AgentTurn turn,
        ClaudeTurnRecorder recorder,
        ClaudeRunState state,
        string? systemPrompt,
        string? sessionId,
        string message,
        CancellationToken ct)
    {
        // Before every start, because the file can be gone or replaced since the last one.
        var program = locator.Resolve(turn.Provider.Profile.ProgramPath, turn.Chat.Workspace);
        if (program.Path is not { } programPath)
        {
            throw ClaudeFailure.NotInstalled(program.Problem!);
        }

        if (permissionAddress.Find() is not { } address)
        {
            throw new AgentTurnException("Claude Code cannot ask for permission, because this backend does not listen on this computer's own address.");
        }

        using var files = fileStore.Create(turn.Chat.Workspace);
        var permissions = new ClaudeTurnPermissions(turn, recorder, approvals, logger, ct);
        using var lease = permissionRegistry.Open(permissions);
        var arguments = ClaudeArguments.Build(
            files.WritePermissionConfig(address, lease.Secret),
            systemPrompt is null ? null : files.WriteSystemPrompt(systemPrompt),
            sessionId,
            turn.Provider.Model);
        var parser = new ClaudeStreamParser(logger);
        try
        {
            return await runner.RunAsync(
                new ClaudeTurnStart(programPath, arguments, turn.Chat.Workspace, message, files.Name),
                async line =>
                {
                    foreach (var ev in parser.Parse(line))
                    {
                        Track(turn.Chat, state, ev);
                        await recorder.HandleAsync(ev);
                        if (ev is ClaudeContextUsed or ClaudeRunFinished)
                        {
                            await ReportContextAsync(turn, recorder, state);
                        }
                    }

                    return state.Result is not null;
                },
                ct);
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Claude Code could not be started");
            throw ClaudeFailure.NotInstalled("Claude Code could not be started. Check the path of the program under Chat providers.");
        }
    }

    /// <summary>Claude Code gives the size of the context only at the end of a run, so it is remembered for the next one.</summary>
    private async Task ReportContextAsync(AgentTurn turn, ClaudeTurnRecorder recorder, ClaudeRunState state)
    {
        var profile = turn.Provider.Profile;
        var model = turn.Provider.Model;
        var size = state.FindContextSize();
        if (size is { } reported)
        {
            try
            {
                providers.SetContextSize(profile.Id, model, reported);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The context size of a model could not be saved");
            }
        }

        if (state.Usage is { } used)
        {
            // Reported again at the end only for the size, so its output must not count twice.
            state.Usage = new ModelUsage(used.ContextTokens);
            size ??= ModelContextSizes.Find(providers.GetList().Find(profile.Id) ?? profile, model);
            await recorder.EmitAsync(chats.SaveContextUsage(turn.Chat, turn.Provider, used, size));
        }
    }

    private void Track(ChatRecord chat, ClaudeRunState state, ClaudeStreamEvent ev)
    {
        switch (ev)
        {
            case ClaudeSessionStarted started when !ClaudeArguments.IsSessionId(started.SessionId):
                logger.LogWarning("Claude Code gave a session id that is not understood, length {Length}", started.SessionId.Length);
                break;
            // Resuming can give a new id, and only that one has the new messages.
            case ClaudeSessionStarted started when chat.ClaudeSession?.Id != started.SessionId:
                chats.SaveClaudeSession(chat, (chat.ClaudeSession ?? new ClaudeSession(started.SessionId, MissingFrom: state.MissingFrom)) with { Id = started.SessionId });
                break;
            case ClaudeContextUsed used:
                state.Usage = new ModelUsage(
                    used.Tokens,
                    used.OutputTokens,
                    state.MessageStarted == 0 ? default : Stopwatch.GetElapsedTime(state.MessageStarted));
                break;
            case ClaudeRunFinished finished:
                state.Result = finished;
                break;
            case ClaudeRequestFailed failed:
                state.ErrorCode = failed.ErrorCode;
                break;
            case ClaudeLimitReached limit:
                state.Limit = limit;
                break;
            case ClaudeMessageStarted or ClaudeTextBlock or ClaudeToolUse:
                // Only the failure of the last request explains why the run ended.
                state.ErrorCode = null;
                state.HasAnswer = true;
                if (ev is ClaudeMessageStarted message)
                {
                    state.Model = message.Model ?? state.Model;
                    state.MessageStarted = Stopwatch.GetTimestamp();
                }

                if (chat.ClaudeSession is { } session && (!session.HasLastMessage || session.InterruptionNote is not null || session.MissingFrom is not null))
                {
                    chats.SaveClaudeSession(chat, session with { HasLastMessage = true, InterruptionNote = null, MissingFrom = null });
                }

                break;
        }
    }

    private static bool IsSessionLost(ClaudeTurnExit exit, ClaudeRunState state) =>
        state.Result is not { IsError: false }
        && (exit.IsSessionLost || state.Result?.ErrorText.Contains("No conversation found", StringComparison.OrdinalIgnoreCase) == true);

    private async Task<AgentTurnException> DescribeFailureAsync(AgentTurn turn, ClaudeTurnExit exit, ClaudeRunState state, CancellationToken ct)
    {
        // What setsid and the shell return for a file that is no program.
        if (state.Result is null && exit.ExitCode is 126 or 127)
        {
            return ClaudeFailure.NotInstalled("Claude Code could not be started. Check the path of the program under Chat providers.");
        }

        var failure = ClaudeFailure.Describe(state.Result, state.ErrorCode, state.Limit);
        if (failure.Code is not null || state.HasAnswer)
        {
            return failure;
        }

        // Nothing came from the model at all; a missing sign-in is the usual reason.
        var programPath = locator.Resolve(turn.Provider.Profile.ProgramPath, turn.Chat.Workspace).Path;
        if (programPath is null)
        {
            return failure;
        }

        var current = await status.ReadAsync(programPath, ct);
        return current.State == ProviderStatusState.NotSignedIn ? ClaudeFailure.NotSignedIn() : failure;
    }
}
