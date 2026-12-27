using System.ClientModel;
using System.ClientModel.Primitives;
using Eling.Backend.Agent.Ports;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using OpenAI;
using OpenAI.Chat;

namespace Eling.Backend.Agent.Infrastructure.Ai;

public sealed class MeaiChatGateway(ILogger<MeaiChatGateway> logger, IHttpClientFactory httpClientFactory) : IChatGateway
{
    /// <summary>Name of the HttpClient registration this gateway uses; the factory owns its handler and its pooled connections.</summary>
    public const string HttpClientName = "eling-chat-gateway";

    /// <summary>
    /// How long a streaming turn may go without its first byte before falling back to
    /// single-shot. Reasoning models routinely think past 20s before emitting their
    /// first content token, so the budget is 60s. A timeout is per turn: the next turn
    /// tries streaming again — an earlier version marked the endpoint dead for the
    /// whole process lifetime, which silently turned every later turn into
    /// non-streaming after one slow first byte.
    /// </summary>
    public TimeSpan StreamFirstByteTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The agent gateway routes a request by session and answers
    /// <c>HTTP 400 (MissingSessionID:)</c> when this header is absent. It is
    /// hardcoded rather than a provider setting: the value is the chat's own id,
    /// which arrives on <see cref="SingleShotRequest.SessionId"/>, so there is
    /// nothing for a user to configure and nothing to get wrong.
    /// </summary>
    private const string SessionHeaderName = "x-opencode-session";

    /// <summary>
    /// Builds a chat client that labels every request with the calling chat's session id.
    /// Each call gets its own HttpClient from the factory, because the session id is a default header on that instance.
    /// </summary>
    private ChatClient CreateChatClient(SingleShotRequest request, ProviderEndpoint provider)
    {
        var httpClient = httpClientFactory.CreateClient(HttpClientName);
        if (!string.IsNullOrWhiteSpace(request.SessionId))
        {
            httpClient.DefaultRequestHeaders.Add(SessionHeaderName, request.SessionId);
        }

        return new ChatClient(
            request.Model,
            new ApiKeyCredential(string.IsNullOrEmpty(provider.ApiKey) ? "no-key" : provider.ApiKey),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(provider.BaseUrl.TrimEnd('/') + "/"),
                Transport = new HttpClientPipelineTransport(httpClient)
            });
    }

    /// <summary>
    /// Maps the stored turn history onto the wire format. An assistant message
    /// that called tools is replayed WITH those tool calls: the tool messages
    /// that follow are only valid as the answer to a declared tool_call, and
    /// the gateway rejects an orphaned one with <c>invalid_request_error</c>.
    /// </summary>
    private static List<ChatMessage> BuildMessages(SingleShotRequest request)
    {
        var messages = new List<ChatMessage>();
        foreach (var message in request.Messages)
        {
            messages.Add(message.Role switch
            {
                AgentRole.System => new SystemChatMessage(message.Text),
                AgentRole.User => new UserChatMessage(message.Text),
                AgentRole.Tool => new ToolChatMessage(message.ToolCallId ?? string.Empty, message.Text),
                _ => BuildAssistantMessage(message)
            });
        }

        return messages;
    }

    private static AssistantChatMessage BuildAssistantMessage(AgentMessage message)
    {
        var assistant = new AssistantChatMessage(message.Text);
        foreach (var call in message.ToolCalls ?? [])
        {
            assistant.ToolCalls.Add(ChatToolCall.CreateFunctionToolCall(
                call.Id,
                call.Name,
                BinaryData.FromString(call.ArgumentsJson)));
        }

        return assistant;
    }

    /// <summary>
    /// Builds the tool block. Kept beside <see cref="BuildMessages"/> because a
    /// tool definition and the assistant message that calls it must never drift
    /// apart — the provider rejects a call to a tool it was not offered.
    /// </summary>
    private static ChatCompletionOptions BuildOptions(SingleShotRequest request)
    {
        var options = new ChatCompletionOptions();
        foreach (var tool in request.Tools)
        {
            options.Tools.Add(ChatTool.CreateFunctionTool(
                tool.Name,
                tool.Description,
                BinaryData.FromString(tool.ParametersJsonSchema)));
        }

        if (options.Tools.Count > 0)
        {
            options.ToolChoice = ChatToolChoice.CreateAutoChoice();
        }

        return options;
    }

    public async Task<SingleShotResult> CompleteAsync(SingleShotRequest request, CancellationToken ct)
    {
        var provider = request.Provider ?? throw new InvalidOperationException("Provider is not configured.");

        try
        {
            var client = CreateChatClient(request, provider);
            var messages = BuildMessages(request);
            var options = BuildOptions(request);

            ClientResult<ChatCompletion> result = await client.CompleteChatAsync(messages, options, ct);
            var completion = result.Value;

            var text = string.Concat(completion.Content
                .Where(p => p.Kind == ChatMessageContentPartKind.Text)
                .Select(p => p.Text));

            var toolCalls = completion.ToolCalls
                .Select(t => new ToolCallRequest(t.Id, t.FunctionName, t.FunctionArguments.ToString()))
                .ToList();

            var finishReason = completion.FinishReason.ToString().ToLowerInvariant();

            return new SingleShotResult(string.IsNullOrEmpty(text) ? null : text, toolCalls, finishReason, completion.Usage is { InputTokenCount: > 0 } usage ? new ModelUsage((long)usage.InputTokenCount + usage.OutputTokenCount) : null);
        }
        catch (Exception ex) when (SecretText.IsIn(ex.ToString(), provider.ApiKey))
        {
            throw WithoutKey(ex, provider);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            logger.LogWarning(ex, "Agent chat completion failed");
            throw;
        }
    }

    public async IAsyncEnumerable<ChatStreamEvent> CompleteStreamingAsync(
        SingleShotRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var provider = request.Provider ?? throw new InvalidOperationException("Provider is not configured.");

        var client = CreateChatClient(request, provider);
        var messages = BuildMessages(request);
        var options = BuildOptions(request);

var pending = new Dictionary<string, PendingToolCall>(StringComparer.Ordinal);
string? currentToolCallId = null;
using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(StreamFirstByteTimeout);
        var enumerator = client.CompleteChatStreamingAsync(messages, options, timeoutCts.Token).GetAsyncEnumerator();
        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync();
                }
                catch (Exception ex) when (SecretText.IsIn(ex.ToString(), provider.ApiKey))
                {
                    throw WithoutKey(ex, provider);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("Provider stream produced no data within {Seconds}s; falling back to single-shot for this turn only", StreamFirstByteTimeout.TotalSeconds);
                    throw new IOException("Provider stream timed out waiting for data.");
                }

                if (!moved)
                {
                    break;
                }

                timeoutCts.CancelAfter(Timeout.InfiniteTimeSpan);
                var update = enumerator.Current;
                if (update.Usage is { InputTokenCount: > 0 } usage)
                {
                    yield return new ChatUsageEvent(usage.InputTokenCount, usage.OutputTokenCount, usage.OutputTokenDetails?.ReasoningTokenCount ?? 0);
                }

                // Normalise through a string before lowercasing: the provider
                // finish reason is an optional enum whose ToString() is not
                // known to be non-null, and a blank reason carries no
                // information worth emitting.
                var streamFinish = update.FinishReason?.ToString();
                if (!string.IsNullOrEmpty(streamFinish))
                {
                    yield return new ChatFinishReasonEvent(streamFinish.ToLowerInvariant());
                }
                if (ReadReasoning(update) is { Length: > 0 } reasoning)
                {
                    yield return new ChatReasoningDelta(reasoning);
                }

                foreach (var part in update.ContentUpdate)
                {
                    if (part.Kind == ChatMessageContentPartKind.Text && !string.IsNullOrEmpty(part.Text))
                    {
                        yield return new ChatTextDelta(part.Text);
                    }
                }

                foreach (var toolUpdate in update.ToolCallUpdates)
            {
                // OpenAI-compatible providers may omit ToolCallId on continuation
                // deltas (only the first chunk of a tool call carries it). The SDK
                // does not surface the delta index, so attribute id-less chunks to
                // the most recently opened tool call, or open a synthetic one.
                var id = toolUpdate.ToolCallId;
                if (string.IsNullOrEmpty(id))
                {
                    id = currentToolCallId ?? $"call_{pending.Count}";
                }
                else
                {
                    currentToolCallId = id;
                }

                if (!pending.TryGetValue(id, out var entry))
                {
                    entry = new PendingToolCall(toolUpdate.FunctionName ?? string.Empty, new System.Text.StringBuilder());
                    pending[id] = entry;
                }
                else if (!string.IsNullOrEmpty(toolUpdate.FunctionName) && string.IsNullOrEmpty(entry.Name))
                {
                    entry = entry with { Name = toolUpdate.FunctionName };
                    pending[id] = entry;
                }

                if (toolUpdate.FunctionArgumentsUpdate != null)
                {
                    entry.Args.Append(toolUpdate.FunctionArgumentsUpdate.ToString());
                }
            }
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }

        foreach (var pair in pending)
        {
            yield return new ChatToolRequest(new ToolCallRequest(pair.Key, pair.Value.Name, pair.Value.Args.ToString()));
        }
    }

    /// <summary>The original exception is not attached, because its text would reach the logs.</summary>
    private IOException WithoutKey(Exception ex, ProviderEndpoint provider)
    {
        var message = SecretText.Redact(ex.Message, provider.ApiKey);
        logger.LogWarning("Agent chat completion failed, and the provider repeated the API key: {Message}", message);
        return new IOException(message);
    }

    /// <summary>
    /// The reasoning text of a chunk. It is not part of the OpenAI format, so the SDK has no property for
    /// it: compatible providers add <c>reasoning_content</c> or <c>reasoning</c> to the delta, and the SDK
    /// keeps such unknown fields in the chunk's patch.
    /// </summary>
    private static string? ReadReasoning(StreamingChatCompletionUpdate update)
    {
#pragma warning disable SCME0001 // The patch is marked experimental and is the only access to unknown fields.
        if (update.Patch.TryGetValue("$.choices[0].delta.reasoning_content"u8, out string? content) && !string.IsNullOrEmpty(content))
        {
            return content;
        }

        return update.Patch.TryGetValue("$.choices[0].delta.reasoning"u8, out string? reasoning) ? reasoning : null;
#pragma warning restore SCME0001
    }
}
