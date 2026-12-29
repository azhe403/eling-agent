using System.Diagnostics;
using System.Text;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Dtos;
using Eling.Backend.Mcp;
using Eling.Core.Exceptions;

namespace Eling.Backend.Agent.Services;

public sealed class AgentTurnService(
    IChatGateway gateway,
    IEnumerable<IAgentTool> tools,
    BackendChatStore chats,
    ProviderStore provider,
    IAgentWorkspaceFactory workspaces,
    AgentApprovalBroker approvals,
    AgentTurnGate gate,
    IClaudeCodeEngine claude,
    ILogger<AgentTurnService> logger)
{
    public const int MaxToolCalls = 100;

    private const string AgentIdentity =
        "You are Eling, an intelligent coding and persistent memory assistant.\n" +
        "Your current working directory (CWD) is: {0}\n" +
        "You must strictly operate within this active workspace directory: {0}\n" +
        "You have direct access to Eling's tools: recall, memory_save, file_read, file_write, file_edit, directory_list, glob, file_search, shell, and the rest of the Eling tool set. " +
        "If a tool reports an error, state it honestly.\n\n";

    private const string LimitNotice =
        "The limit of tool calls for this turn is reached and no more tools can run. Answer now with what you have found so far, and say what is still unfinished.";

    private const string OtherToolsNotice =
        "\nParts of this chat were answered by Claude Code, which has other tools (such as Bash, Read and Edit). Call only the tools you are given now.";

    private readonly AgentCompletionRunner completions = new(gateway, logger);

    public Task<TurnResponse> SendAsync(
        string workspace,
        string? chatId,
        string message,
        CancellationToken ct,
        ApprovalMode approvalMode = ApprovalMode.Ask,
        string? providerId = null,
        string? model = null) =>
        RunTurnAsync(workspace, chatId, message, ct, onEvent: null, approvalMode, providerId: providerId, model: model);

    public async Task<TurnResponse> RunTurnAsync(
        string workspace,
        string? chatId,
        string message,
        CancellationToken requestCt,
        Func<TurnStreamEvent, Task>? onEvent,
        ApprovalMode approvalMode = ApprovalMode.Ask,
        bool isRetry = false,
        string? providerId = null,
        string? model = null)
    {
        requestCt.ThrowIfCancellationRequested();
        EnsureWorkspaceExists(workspace);
        using var requestedChat = string.IsNullOrEmpty(chatId) ? null : await gate.EnterAsync(chatId, requestCt);
        // Before a new chat is created, so that a turn without a provider leaves no empty chat behind.
        var resolved = ChatProviderResolver.Resolve(provider.GetList(), chats.Find(workspace, chatId), providerId, model);
        var chat = chats.GetOrCreate(workspace, chatId);
        using var createdChat = chat.Id == chatId ? null : await gate.EnterAsync(chat.Id, requestCt);
        var ct = (createdChat ?? requestedChat)!.Token;

        // The chat's own folder, which is also the one in the prompt.
        var bound = workspaces.Create(chat.Workspace);
        var turn = new AgentTurn(
            chat,
            tools.Select(tool => tool.BindTo(bound)).ToList(),
            resolved,
            approvalMode,
            onEvent);

        // The client shows a retried message once, and the model continues from the tools that already ran.
        var isContinuation = isRetry && IsUnanswered(chat, message);
        var notice = chats.StartTurn(chat, isContinuation ? null : new AgentMessage(AgentRole.User, message), resolved);
        await turn.EmitAsync(new TurnStarted(chat.Id, notice));

        string finalText;
        try
        {
            finalText = resolved.Profile.Kind switch
            {
                LlmProviderKind.Api => await RunApiAsync(turn, bound, message, ct),
                LlmProviderKind.ClaudeCode => await claude.RunAsync(turn, bound, message, isContinuation, ct),
                _ => throw new InvalidOperationException($"No engine for providers of kind {resolved.Profile.Kind}.")
            };
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested)
            {
                logger.LogInformation("Agent turn stopped by the user after {Count} tool call(s)", turn.Calls.Count);
            }
            else
            {
                logger.LogWarning(ex, "Agent turn failed after {Count} tool call(s)", turn.Calls.Count);
            }

            AppendAssistant(chat, turn.StreamedText.ToString(), [], isPartial: true);
            if (ct.IsCancellationRequested && !requestCt.IsCancellationRequested)
            {
                throw new InvalidOperationException(AgentTurnGate.ChatDeleted, ex);
            }

            throw;
        }

        logger.LogInformation(
            "Agent turn finished: executed={Executed}, finalLen={FinalLen}",
            turn.Calls.Count,
            finalText.Length);

        var response = new TurnResponse(chat.Id, finalText, turn.Calls);
        await turn.EmitAsync(new TurnDone(response));
        return response;
    }

    private async Task<string> RunApiAsync(AgentTurn turn, AgentWorkspace bound, string message, CancellationToken ct)
    {
        // Kept on the chat and saved with its next message, so later turns have it too.
        if (string.IsNullOrEmpty(turn.Chat.RecalledContext))
        {
            turn.Chat.RecalledContext = await AutoRecallContext.BuildAsync(bound, message, logger, ct);
        }

        return await RunLoopAsync(turn, ct);
    }

    private async Task<string> RunLoopAsync(AgentTurn turn, CancellationToken ct)
    {
        var chat = turn.Chat;
        var systemPrompt = string.Format(AgentIdentity, chat.Workspace) + ServerInstructions.Default;
        if (!string.IsNullOrEmpty(chat.RecalledContext))
        {
            systemPrompt += "\n" + chat.RecalledContext;
        }

        if (chat.ClaudeSession is not null)
        {
            systemPrompt += OtherToolsNotice;
        }

        var definitions = turn.Tools
            .Select(t => new ToolDefinition(t.Name, t.Description, t.ParametersJsonSchema))
            .ToList();

        var profile = turn.Provider.Profile;
        var endpoint = new ProviderEndpoint(profile.BaseUrl!, profile.ApiKey);
        var model = string.IsNullOrWhiteSpace(turn.Provider.Model) ? "default" : turn.Provider.Model;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var limitReached = turn.Calls.Count >= MaxToolCalls;
            var messages = new List<AgentMessage> { new(AgentRole.System, systemPrompt) };
            messages.AddRange(AgentHistory.Prepare(chat.Messages));
            if (limitReached)
            {
                messages.Add(new AgentMessage(AgentRole.User, LimitNotice));
            }

            var request = new SingleShotRequest(model, messages, limitReached ? [] : definitions, chat.Id, endpoint);
            var completion = await completions.RunAsync(request, turn.StreamedText, turn.OnEvent, ct);
            if (completion.Usage is { } used)
            {
                // Read again, because the sizes can be loaded while the turn runs.
                var current = provider.GetList().Find(profile.Id) ?? profile;
                await turn.EmitAsync(chats.SaveContextUsage(chat, turn.Provider, used, ModelContextSizes.Find(current, turn.Provider.Model)));
            }

            var text = completion.AssistantText ?? string.Empty;
            var calls = limitReached ? [] : WithUniqueIds(completion.ToolCalls, chat);

            logger.LogInformation(
                "Agent hop finished: toolCalls={ToolCount}, finishReason={FinishReason}, textLen={TextLen}",
                calls.Count,
                completion.FinishReason ?? "(null)",
                text.Length);

            if (limitReached && string.IsNullOrWhiteSpace(text))
            {
                text = $"Stopped after {MaxToolCalls} tool calls. The model gave no final answer; send a message to continue.";
                await turn.EmitAsync(new TurnTextDelta(text));
            }

            // The tool calls must ride along with the assistant message: a tool result is only
            // valid as the answer to a declared call, and providers reject an orphaned one.
            AppendAssistant(chat, text, calls);
            turn.StreamedText.Clear();
            if (calls.Count == 0)
            {
                return text;
            }

            await RunToolCallsAsync(turn, calls, ct);
        }
    }

    /// <summary>Runs the calls in order. However this ends, every call has a stored result afterwards.</summary>
    private async Task RunToolCallsAsync(AgentTurn turn, IReadOnlyList<ToolCallRequest> calls, CancellationToken ct)
    {
        var answered = 0;
        try
        {
            foreach (var call in calls)
            {
                var dto = new ToolCallDto(call.Id, call.Name, call.ArgumentsJson);
                await turn.EmitAsync(new TurnToolCall(dto));
                AgentToolResult result;
                if (turn.Calls.Count >= MaxToolCalls)
                {
                    result = new AgentToolResult($"error: not run, the limit of {MaxToolCalls} tool calls per turn is reached.", ToolOutcome.Error);
                }
                else
                {
                    turn.Calls.Add(dto);
                    result = await RunToolCallAsync(turn, dto, ct);
                }

                // Stored before it is sent: the tool has run, even when the client is already gone.
                chats.Append(turn.Chat, new AgentMessage(AgentRole.Tool, result.Output, call.Id, call.Name, IsError: result.IsError, Outcome: result.Outcome));
                answered++;
                await turn.EmitAsync(new TurnToolResult(call.Id, call.Name, result.Output, result.Outcome, result.DurationMs));
            }
        }
        catch (Exception ex)
        {
            var outcome = ct.IsCancellationRequested ? ToolOutcome.Stopped : ToolOutcome.Error;
            var note = outcome == ToolOutcome.Stopped
                ? "error: stopped by the user before this call finished. It may have run partly."
                : "error: the turn failed before this call finished.";
            logger.LogInformation(ex, "Closing {Count} unanswered tool call(s)", calls.Count - answered);
            foreach (var call in calls.Skip(answered))
            {
                chats.Append(turn.Chat, new AgentMessage(AgentRole.Tool, note, call.Id, call.Name, IsError: true, Outcome: outcome));
            }

            throw;
        }
    }

    private async Task<AgentToolResult> RunToolCallAsync(AgentTurn turn, ToolCallDto call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tool = turn.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Name, StringComparison.OrdinalIgnoreCase));
        if (tool is null)
        {
            logger.LogWarning("Agent tool not available: '{Name}'. Registered: {Registered}", call.Name, string.Join(",", turn.Tools.Select(t => t.Name)));
            return new AgentToolResult($"error: tool not available: {call.Name}", ToolOutcome.Error);
        }

        // Checked before asking, so the user is never asked to allow a call that cannot run.
        if (!AgentToolJson.IsJsonObject(call.Arguments, logger))
        {
            return new AgentToolResult("error: the arguments are not a valid JSON object. Send the complete arguments again.", ToolOutcome.Error);
        }

        if (AgentToolArguments.FindProblem(call.Arguments, tool.ParametersJsonSchema, logger) is { } problem)
        {
            logger.LogInformation("Agent tool arguments rejected: name={Name}, problem={Problem}", call.Name, problem);
            return new AgentToolResult($"error: not run, {problem} Send the corrected arguments again.", ToolOutcome.Error);
        }

        ToolApproval? approval;
        try
        {
            approval = turn.ApprovalMode == ApprovalMode.Auto ? null : await FindApprovalAsync(tool, call, ct);
        }
        catch (PathSandboxException ex)
        {
            logger.LogInformation(ex, "Agent tool {Name} refused: its target is outside the workspace", call.Name);
            return new AgentToolResult($"error: {ex.Message}", ToolOutcome.Error);
        }

        if (await FindDenialAsync(turn, approval, call, ct) is { } denial)
        {
            return new AgentToolResult(denial, ToolOutcome.Denied);
        }

        // An answer can arrive while the user stops the turn; stopping wins.
        ct.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        AgentToolResult result;
        try
        {
            var output = await tool.ExecuteAsync(call.Arguments, ct) ?? string.Empty;
            result = new AgentToolResult(output, AgentToolJson.IsErrorEnvelope(output, logger) ? ToolOutcome.Error : ToolOutcome.Ok, ElapsedMs(started));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Agent tool {Name} failed", call.Name);
            result = new AgentToolResult($"error: {ex.Message}", ToolOutcome.Error, ElapsedMs(started));
        }

        logger.LogInformation(
            "Agent tool executed: name={Name}, argsLen={ArgsLen}, outputLen={OutputLen}, outcome={Outcome}, durationMs={DurationMs}",
            call.Name,
            call.Arguments.Length,
            result.Output.Length,
            result.Outcome,
            result.DurationMs);
        return result;
    }

    /// <summary>What the user has to allow. A call whose approval cannot be worked out asks, and only for itself.</summary>
    private async Task<ToolApproval?> FindApprovalAsync(IAgentTool tool, ToolCallDto call, CancellationToken ct)
    {
        try
        {
            return await tool.GetApprovalAsync(call.Arguments, ct);
        }
        catch (Exception ex) when (ex is not PathSandboxException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Agent tool {Name}: the arguments could not be checked, so the user is asked", call.Name);
            return new ToolApproval("Eling could not check what this call does.", $"{tool.Name}:{Guid.NewGuid():N}");
        }
    }

    /// <summary>Asks the user when needed. Returns the text for the model when the call must not run.</summary>
    private async Task<string?> FindDenialAsync(AgentTurn turn, ToolApproval? approval, ToolCallDto call, CancellationToken ct)
    {
        if (approval is null
            || approvals.IsGranted(turn.Chat.Id, approval.SessionGrantKey)
            || approvals.IsAllowedByRule(turn.Chat.Workspace, approval.Command))
        {
            return null;
        }

        if (turn.OnEvent is null)
        {
            return "error: denied. This tool needs the user's approval, and this request cannot ask for it.";
        }

        using var pending = approvals.Open(turn.Chat.Id, approval.SessionGrantKey, turn.Chat.Workspace, approval.Command);
        var patterns = approvals.Offer(turn.Chat.Workspace, approval.Command);
        await turn.EmitAsync(new TurnApprovalRequested(pending.Id, call, approval.Reason, patterns));
        var answer = await pending.WaitAsync(ct);
        logger.LogInformation("Agent tool approval: name={Name}, decision={Decision}", call.Name, answer.Decision);
        await turn.EmitAsync(new TurnApprovalResolved(pending.Id, call.Id, ApprovalWire.Format(answer.Decision)));
        if (answer.Decision != ApprovalDecision.Deny)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(answer.Note)
            ? "error: the user denied this call. Do not repeat it; choose another way or ask the user."
            : $"error: the user denied this call. The user's note: {answer.Note.Trim()}";
    }

    /// <summary>
    /// True when the message is stored and its turn did not finish. A message can also fail before it
    /// is stored; then the last stored one is older, may have the same text, and has its answer.
    /// </summary>
    private static bool IsUnanswered(ChatRecord chat, string message)
    {
        var last = chat.Messages.FindLastIndex(m => m.Role == AgentRole.User);
        return last >= 0
            && chat.Messages[last].Text == message
            && !chat.Messages.Skip(last + 1).Any(m => m is { Role: AgentRole.Assistant, IsPartial: false, ToolCalls: null or { Count: 0 } });
    }

    private void AppendAssistant(ChatRecord chat, string text, IReadOnlyList<ToolCallRequest> calls, bool isPartial = false)
    {
        if (calls.Count > 0 || !string.IsNullOrWhiteSpace(text))
        {
            chats.Append(chat, new AgentMessage(AgentRole.Assistant, text, ToolCalls: calls.Count > 0 ? calls : null, IsPartial: isPartial));
        }
    }

    /// <summary>Some providers omit call ids or reuse them in every response; results are matched by id.</summary>
    private static IReadOnlyList<ToolCallRequest> WithUniqueIds(IReadOnlyList<ToolCallRequest> calls, ChatRecord chat)
    {
        var used = chat.Messages
            .SelectMany(m => m.ToolCalls ?? [])
            .Select(call => call.Id)
            .ToHashSet(StringComparer.Ordinal);
        return calls
            .Select(call => call with
            {
                Id = !string.IsNullOrWhiteSpace(call.Id) && used.Add(call.Id) ? call.Id : $"call_{Guid.NewGuid():N}",
                ArgumentsJson = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson
            })
            .ToList();
    }

    private static void EnsureWorkspaceExists(string workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace) || !Path.IsPathFullyQualified(workspace))
        {
            throw new InvalidOperationException($"The workspace must be an absolute folder path: '{workspace}'.");
        }

        if (!Directory.Exists(workspace))
        {
            throw new InvalidOperationException($"The workspace folder does not exist: {workspace}");
        }
    }

    private static long ElapsedMs(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
