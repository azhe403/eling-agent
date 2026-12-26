using System.IO.Pipelines;
using System.Text;
using System.Text.Json;

namespace Eling.Desktop.Tests;

/// <summary>The backend's end of one open chat stream.</summary>
internal sealed class ChatTestStream(Pipe pipe)
{
    public async Task SendAsync(string eventName, object data) =>
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(
            $"event: {eventName}\ndata: {JsonSerializer.Serialize(data)}\n\n"));

    public Task StartedAsync(string chatId, string? notice = null) => SendAsync("started", new { chatId, notice });

    public Task ContextAsync(long usedTokens, long? maxTokens, long outputTokens = 0, long outputMs = 0) =>
        SendAsync("context", new { usedTokens, maxTokens, outputTokens, outputMs });

    public Task DeltaAsync(string delta) => SendAsync("delta", new { delta });

    public Task ToolAsync(string id, string name, string arguments) => SendAsync("tool", new { id, name, arguments });

    public Task ToolResultAsync(string id, string name, string output, bool isError = false, string? outcome = null) =>
        SendAsync("tool_result", new { id, name, output, isError, outcome, durationMs = 1500 });

    public Task ApprovalAsync(string approvalId, string callId, string name, string arguments) =>
        SendAsync("approval", new { approvalId, callId, name, arguments, reason = "changes files" });

    public Task ApprovalResolvedAsync(string approvalId, string callId, string decision) =>
        SendAsync("approval_resolved", new { approvalId, callId, decision });

    public async Task DoneAsync(string chatId, string assistant)
    {
        await SendAsync("done", new { chatId, assistant, toolCalls = Array.Empty<object>() });
        Close();
    }

    public async Task FailedAsync(string message, string? code)
    {
        await SendAsync("failed", new { message, code });
        Close();
    }

    public void Close() => pipe.Writer.Complete();
}
