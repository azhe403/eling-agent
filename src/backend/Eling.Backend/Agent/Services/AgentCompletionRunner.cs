using System.Diagnostics;
using System.Text;
using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Gets one complete assistant message from the provider. A stream that breaks and an answer cut off
/// at the output limit are both continued from the text received so far, so nothing is shown twice.
/// </summary>
public sealed class AgentCompletionRunner(IChatGateway gateway, ILogger logger)
{
    private const int MaxContinuations = 5;
    private const int MinRepeatedChars = 8;
    private const int MaxRepeatedChars = 2_000;
    private static readonly TimeSpan FallbackTimeout = TimeSpan.FromMinutes(2);

    private const string ContinuePrompt =
        "Your previous message was cut off. Continue exactly where you left off without repeating previous text.";

    /// <param name="request">The request for this assistant message.</param>
    /// <param name="text">Receives the text as it arrives, so the caller still has it when this throws.</param>
    /// <param name="emit">Receives stream events; null asks for a single response instead of a stream.</param>
    /// <param name="ct">Cancelled when the user stops the turn.</param>
    public async Task<SingleShotResult> RunAsync(
        SingleShotRequest request,
        StringBuilder text,
        Func<TurnStreamEvent, Task>? emit,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var current = attempt == 0 ? request : Continue(request, text);
            SingleShotResult result;
            if (emit is null)
            {
                result = await gateway.CompleteAsync(current, ct);
                text.Append(result.AssistantText);
            }
            else
            {
                result = await StreamAsync(current, request, text, emit, ct);
            }

            var wasCutOff = result.ToolCalls.Count == 0
                && string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase);
            if (!wasCutOff || attempt == MaxContinuations)
            {
                return result with { AssistantText = text.ToString() };
            }

            logger.LogInformation("Provider stopped due to length limit. Requesting continuation {Attempt}.", attempt + 1);
        }
    }

    private async Task<SingleShotResult> StreamAsync(
        SingleShotRequest current,
        SingleShotRequest original,
        StringBuilder text,
        Func<TurnStreamEvent, Task> emit,
        CancellationToken ct)
    {
        var calls = new List<ToolCallRequest>();
        string? finishReason = null;
        ModelUsage? usage = null;
        var firstPart = 0L;
        var lastPart = 0L;
        var hasReasoning = false;
        IAsyncEnumerator<ChatStreamEvent>? stream = null;
        try
        {
            while (true)
            {
                // Only provider failures fall back. A failed emit means the client is gone.
                try
                {
                    stream ??= gateway.CompleteStreamingAsync(current, ct).GetAsyncEnumerator(ct);
                    if (!await stream.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Streaming failed after {Length} characters, falling back to single-shot completion", text.Length);
                    return await FallBackAsync(current, original, text, emit, ct);
                }

                if (stream.Current is ChatTextDelta or ChatReasoningDelta or ChatToolRequest)
                {
                    lastPart = Stopwatch.GetTimestamp();
                    firstPart = firstPart == 0 ? lastPart : firstPart;
                }

                switch (stream.Current)
                {
                    case ChatTextDelta delta:
                        text.Append(delta.Delta);
                        await emit(new TurnTextDelta(delta.Delta));
                        break;
                    case ChatReasoningDelta reasoning:
                        hasReasoning = true;
                        await emit(new TurnReasoningDelta(reasoning.Delta));
                        break;
                    case ChatToolRequest request:
                        calls.Add(request.Call);
                        break;
                    case ChatFinishReasonEvent finish:
                        finishReason = finish.Reason;
                        break;
                    case ChatUsageEvent counted:
                        // Thinking that was not sent happened before the first part, so it would make the speed too high.
                        usage = new ModelUsage(
                            counted.InputTokens + counted.OutputTokens,
                            hasReasoning ? counted.OutputTokens : Math.Max(0, counted.OutputTokens - counted.ReasoningTokens));
                        break;
                }
            }

            return new SingleShotResult(null, calls, finishReason, usage is null ? null : usage with { OutputTime = Stopwatch.GetElapsedTime(firstPart, lastPart) });
        }
        finally
        {
            if (stream is not null)
            {
                await stream.DisposeAsync();
            }
        }
    }

    private async Task<SingleShotResult> FallBackAsync(
        SingleShotRequest current,
        SingleShotRequest original,
        StringBuilder text,
        Func<TurnStreamEvent, Task> emit,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FallbackTimeout);
        SingleShotResult result;
        try
        {
            result = await gateway.CompleteAsync(text.Length == 0 ? current : Continue(original, text), timeout.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Single-shot fallback timed out");
            throw new IOException("Provider chat request timed out.", ex);
        }

        var addition = RemoveRepeatedStart(text.ToString(), result.AssistantText ?? string.Empty);
        if (addition.Length > 0)
        {
            text.Append(addition);
            await emit(new TurnTextDelta(addition));
        }

        return result;
    }

    private static SingleShotRequest Continue(SingleShotRequest request, StringBuilder text)
    {
        var messages = request.Messages.ToList();
        if (!string.IsNullOrWhiteSpace(text.ToString()))
        {
            messages.Add(new AgentMessage(AgentRole.Assistant, text.ToString()));
        }

        messages.Add(new AgentMessage(AgentRole.User, ContinuePrompt));
        return request with { Messages = messages };
    }

    /// <summary>
    /// Drops the start of <paramref name="continuation"/> that repeats what was already shown: the
    /// whole earlier text, or its ending. Short overlaps are kept, since they can be coincidence.
    /// </summary>
    internal static string RemoveRepeatedStart(string shown, string continuation)
    {
        if (shown.Length == 0)
        {
            return continuation;
        }

        if (continuation.StartsWith(shown, StringComparison.Ordinal))
        {
            return continuation[shown.Length..];
        }

        var longest = Math.Min(MaxRepeatedChars, Math.Min(shown.Length, continuation.Length));
        for (var length = longest; length >= MinRepeatedChars; length--)
        {
            if (shown.AsSpan().EndsWith(continuation.AsSpan(0, length), StringComparison.Ordinal))
            {
                return continuation[length..];
            }
        }

        return continuation;
    }
}
