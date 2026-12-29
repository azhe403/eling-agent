using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>Answers the permission requests of one turn.</summary>
public sealed class ClaudeTurnPermissions(
    AgentTurn turn,
    ClaudeTurnRecorder recorder,
    AgentApprovalBroker approvals,
    ILogger logger,
    CancellationToken turnToken)
{
    private const string DeniedMessage = "The user denied this call. Do not repeat it; choose another way or ask the user.";

    /// <summary>The output can arrive a little later than the request about the same call.</summary>
    private static readonly TimeSpan OutputDelay = TimeSpan.FromMilliseconds(300);

    /// <param name="arguments">The arguments of the permission tool: tool_name, input and tool_use_id.</param>
    /// <param name="requestToken">Ends when Claude Code no longer waits for the answer.</param>
    public async Task<string> DecideAsync(IDictionary<string, JsonElement>? arguments, CancellationToken requestToken)
    {
        if (ReadString(arguments, "tool_name") is not { Length: > 0 } tool
            || ReadString(arguments, "tool_use_id") is not { Length: > 0 } callId
            || arguments is null
            || !arguments.TryGetValue("input", out var input)
            || input.ValueKind != JsonValueKind.Object)
        {
            logger.LogWarning("Claude Code sent a permission request that is not understood");
            return ClaudePermissionReply.Deny("Eling could not read this permission request.");
        }

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(turnToken, requestToken);
        try
        {
            waiting.Token.ThrowIfCancellationRequested();
            var call = new ToolCallDto(callId, tool, input.GetRawText());
            if (await FindDenialAsync(call, input, waiting.Token) is { } denial)
            {
                return ClaudePermissionReply.Deny(denial);
            }

            // An answer can arrive while the user stops the turn; stopping wins.
            waiting.Token.ThrowIfCancellationRequested();
            return ClaudePermissionReply.Allow(call.Arguments);
        }
        catch (Exception ex)
        {
            if (waiting.IsCancellationRequested)
            {
                logger.LogInformation("A Claude Code permission request ended without an answer");
            }
            else
            {
                logger.LogWarning("A Claude Code permission request failed ({Reason}) and is denied", ex.GetType().Name);
            }

            return ClaudePermissionReply.Deny("Eling could not ask the user, so this call is not allowed.");
        }
    }

    /// <summary>Asks the user when needed. Returns the text for the model when the call must not run.</summary>
    private async Task<string?> FindDenialAsync(ToolCallDto call, JsonElement input, CancellationToken ct)
    {
        var grant = JsonSerializer.Serialize(new[] { "claude-code", call.Name, ComparedInput(call.Name, input) });
        var command = ReadCommand(call.Name, input);
        if (turn.ApprovalMode == ApprovalMode.Auto
            || approvals.IsGranted(turn.Chat.Id, grant)
            || approvals.IsAllowedByRule(turn.Chat.Workspace, command))
        {
            return null;
        }

        if (turn.OnEvent is null)
        {
            return "This call needs the user's approval, and this request cannot ask for it.";
        }

        using var pending = approvals.Open(turn.Chat.Id, grant, turn.Chat.Workspace, command);
        var request = new TurnApprovalRequested(pending.Id, call, Describe(call.Name), approvals.Offer(turn.Chat.Workspace, command));
        await recorder.RequestApprovalAsync(call, request, OutputDelay, ct);
        ApprovalAnswer answer;
        try
        {
            answer = await pending.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (!turnToken.IsCancellationRequested)
        {
            // Claude Code gave up on this question, so the client must not keep showing it.
            logger.LogInformation("Claude Code no longer waits for a permission");
            await recorder.ResolveApprovalAsync(new TurnApprovalResolved(pending.Id, call.Id, ApprovalWire.Format(ApprovalDecision.Deny)), isDenied: false);
            throw;
        }

        var isDenied = answer.Decision == ApprovalDecision.Deny;
        logger.LogInformation("Claude Code tool approval: decision={Decision}", answer.Decision);
        await recorder.ResolveApprovalAsync(new TurnApprovalResolved(pending.Id, call.Id, ApprovalWire.Format(answer.Decision)), isDenied);
        if (!isDenied)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(answer.Note)
            ? DeniedMessage
            : $"The user denied this call. The user's note: {answer.Note.Trim()}";
    }

    /// <summary>The command line that patterns are matched against. A call that leaves the sandbox is always asked.</summary>
    private static CommandRequest? ReadCommand(string tool, JsonElement input) =>
        tool == "Bash"
        && input.TryGetProperty("command", out var line)
        && line.ValueKind == JsonValueKind.String
        && !(input.TryGetProperty("dangerouslyDisableSandbox", out var unsandboxed) && unsandboxed.ValueKind == JsonValueKind.True)
            ? new CommandRequest(line.GetString()!, ShellDialect.Posix)
            : null;

    /// <summary>
    /// What "allow for this chat" compares. The description of a command is free text that the model words
    /// differently each time; everything else has to be the same.
    /// </summary>
    private static string ComparedInput(string tool, JsonElement input)
    {
        var fields = input.EnumerateObject().Where(field => tool != "Bash" || field.Name != "description");
        return string.Join(',', fields.Select(field => $"{JsonSerializer.Serialize(field.Name)}:{field.Value.GetRawText()}"));
    }

    private static string Describe(string tool) => tool switch
    {
        "Bash" => "Runs a command with your user account.",
        "Edit" or "Write" or "NotebookEdit" => "Changes a file.",
        "Read" or "Glob" or "Grep" => "Reads files that Claude Code does not read without asking.",
        "WebFetch" or "WebSearch" => "Sends a request to the internet.",
        _ => "Claude Code asks before it uses this tool."
    };

    private static string? ReadString(IDictionary<string, JsonElement>? arguments, string name) =>
        arguments is not null && arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
