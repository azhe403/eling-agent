using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Endpoints;

public static class AgentChatEndpoints
{
    // One line per frame: an SSE data field ends at the line break.
    private static readonly JsonSerializerOptions StreamJsonOptions = new(JsonDefaults.Shared)
    {
        WriteIndented = false
    };

    public static WebApplication MapAgentChatEndpoints(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Agent.Chat");

        var chats = app.MapGroup("/api/agent/chats");
        chats.MapDelete("/{id}", async (BackendChatStore store, AgentApprovalBroker approvals, AgentTurnGate gate, string id) =>
        {
            // Held until the file is gone, so no turn can start in between.
            using var stopped = await gate.StopAsync(id);
            if (stopped is null)
            {
                logger.LogWarning("The turn of deleted chat {Id} is still running; it can no longer save", id);
            }

            approvals.ForgetChat(id);
            return store.Delete(id) ? Results.NoContent() : Results.NotFound();
        });
        chats.MapGet("/", (BackendChatStore store, string workspace) =>
            TypedResults.Ok(store.List(workspace)));
        chats.MapGet("/{id}", (BackendChatStore store, string id) =>
        {
            var chat = store.Get(id);
            if (chat is null)
            {
                return Results.NotFound("Chat not found.");
            }

            return Results.Ok(chat.Messages.Select(m => new ChatMessageDto(
                m.Role.ToString(),
                m.Text,
                m.ToolName,
                m.ToolCallId,
                m.ToolCalls?.Select(c => new ToolCallDto(c.Id, c.Name, c.ArgumentsJson)).ToList(),
                ToolOutcome.Of(m) is not (null or ToolOutcome.Ok),
                ToolOutcome.Of(m))).ToList());
        });
        chats.MapGet("/{id}/selection", (BackendChatStore store, ProviderStore providers, string id) =>
            store.Get(id) is { } chat
                ? Results.Ok(ChatProviderResolver.Describe(providers.GetList(), chat))
                : Results.NotFound("Chat not found."));
        chats.MapPut("/{id}/selection", (BackendChatStore store, ProviderStore providers, string id, ChatSelectionRequest req) =>
        {
            var list = providers.GetList();
            try
            {
                return store.ChangeSelection(id, chat => ChatProviderResolver.Select(list, chat, req.ProviderId, req.Model)) is { } changed
                    ? Results.Ok(ChatProviderResolver.Describe(list, changed))
                    : Results.NotFound("Chat not found.");
            }
            catch (ProviderRequestException ex)
            {
                logger.LogInformation("Provider choice of chat {Id} rejected: {Reason}", id, ex.Message);
                return ex.IsConflict ? Results.Conflict(ex.Message) : Results.BadRequest(ex.Message);
            }
        });
        chats.MapPost("/", (AgentTurnService turns, SendMessageRequest req, CancellationToken ct) =>
            SendAsync(turns, req, req.ChatId, logger, ct));
        chats.MapPost("/{id}/messages", (AgentTurnService turns, string id, SendMessageRequest req, CancellationToken ct) =>
            SendAsync(turns, req, id, logger, ct));
        chats.MapPost("/{chatId}/approvals/{approvalId}", (AgentApprovalBroker approvals, string chatId, string approvalId, ApprovalDecisionRequest req) =>
        {
            if (ApprovalWire.ParseDecision(req.Decision) is not { } decision)
            {
                return Results.BadRequest("Unknown decision. Use allow, allow_session or deny.");
            }

            if (req.Patterns is { Count: > 0 } patterns)
            {
                if (decision != ApprovalDecision.Allow)
                {
                    return Results.BadRequest("Patterns can only be saved with allow.");
                }

                var saved = approvals.AllowAndSave(chatId, approvalId, patterns);
                logger.LogInformation("Allow patterns of chat {Id}: count={Count}, result={Result}", chatId, patterns.Count, saved);
                return saved switch
                {
                    PatternSaveResult.Saved => Results.NoContent(),
                    PatternSaveResult.UnknownApproval => Results.NotFound("This approval is unknown or already answered."),
                    PatternSaveResult.InvalidPattern => Results.BadRequest("A pattern is one plain command, optionally ending in *."),
                    _ => Results.Problem(statusCode: 500, title: "The patterns could not be saved. See the backend log.")
                };
            }

            return approvals.TryResolve(chatId, approvalId, new ApprovalAnswer(decision, req.Note))
                ? Results.NoContent()
                : Results.NotFound("This approval is unknown or already answered.");
        });
        var allowRules = app.MapGroup("/api/agent/allow-rules");
        allowRules.MapGet("/", (AllowRuleStore store) =>
            store.TryList() is { } patterns
                ? Results.Ok(patterns.OrderBy(pattern => pattern, StringComparer.OrdinalIgnoreCase).ThenBy(pattern => pattern, StringComparer.Ordinal))
                : Results.Problem(statusCode: 500, title: "The allow patterns cannot be read. See the backend log."));
        allowRules.MapPost("/", (AgentApprovalBroker approvals, AllowRuleRequest req) =>
        {
            if (req.Pattern is not { } pattern)
            {
                return Results.BadRequest("A pattern is one plain command, optionally ending in *.");
            }

            var saved = approvals.AddPatterns([pattern]);
            logger.LogInformation("Allow pattern added: result={Result}", saved);
            return saved switch
            {
                PatternSaveResult.Saved => Results.NoContent(),
                PatternSaveResult.InvalidPattern => Results.BadRequest("A pattern is one plain command, optionally ending in *."),
                _ => Results.Problem(statusCode: 500, title: "The pattern could not be saved. See the backend log.")
            };
        });
        allowRules.MapPut("/", (AgentApprovalBroker approvals, string pattern, AllowRuleRequest req) =>
        {
            if (req.Pattern is not { } replacement)
            {
                return Results.BadRequest("A pattern is one plain command, optionally ending in *.");
            }

            var edited = approvals.EditPattern(pattern, replacement);
            logger.LogInformation("Allow pattern edited: result={Result}", edited);
            return edited switch
            {
                PatternEditResult.Edited => Results.NoContent(),
                PatternEditResult.NotFound => Results.NotFound("This pattern is not saved. Reload the list."),
                PatternEditResult.InvalidPattern => Results.BadRequest("A pattern is one plain command, optionally ending in *."),
                _ => Results.Problem(statusCode: 500, title: "The pattern could not be changed. See the backend log.")
            };
        });
        allowRules.MapDelete("/", (AllowRuleStore store, string pattern) =>
            store.Remove(pattern)
                ? Results.NoContent()
                : Results.Problem(statusCode: 500, title: "The pattern could not be removed. See the backend log."));
        chats.MapPost("/stream", async (HttpContext ctx, AgentTurnService turns, SendMessageRequest req, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";

            async Task Write(TurnStreamEvent ev)
            {
                var frame = ToFrame(ev);
                if (ev is TurnStarted || ev is TurnDone || ev is TurnFailed)
                {
                    logger.LogInformation("Stream emit {Kind}", frame.Kind);
                }

                var json = JsonSerializer.Serialize(frame.Payload, StreamJsonOptions);
                await ctx.Response.WriteAsync($"event: {frame.Kind}\ndata: {json}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
            }

            try
            {
                logger.LogInformation("Stream turn begin workspace={Workspace}", req.Workspace);
                await turns.RunTurnAsync(req.Workspace, req.ChatId, req.Message, ct, Write, ApprovalWire.ParseMode(req.ApprovalMode), req.Retry, req.ProviderId, req.Model);
            }
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                // Closing the request is how the client stops a turn; nobody is left to write to.
                logger.LogInformation("Agent chat stream closed by the client ({Reason})", ex.GetType().Name);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "Agent chat stream rejected");
                await Write(new TurnFailed(ex.Message, (ex as AgentTurnException)?.Code));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Agent chat stream failed");
                await Write(new TurnFailed(ex.Message));
            }
        });

        return app;
    }

    private static async Task<IResult> SendAsync(
        AgentTurnService turns,
        SendMessageRequest req,
        string? chatId,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            var turn = await turns.SendAsync(req.Workspace, chatId, req.Message, ct, ApprovalWire.ParseMode(req.ApprovalMode), req.ProviderId, req.Model);
            return Results.Ok(turn);
        }
        catch (Exception ex) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Agent chat request closed by the client ({Reason})", ex.GetType().Name);
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Agent chat rejected");
            return Results.BadRequest(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Agent chat turn failed");
            return Results.Problem(statusCode: 500, title: "Agent chat turn failed", detail: ex.Message);
        }
    }

    private static SSEEventFrame ToFrame(TurnStreamEvent ev) => ev switch
    {
        TurnStarted started => new SSEEventFrame("started", new { chatId = started.ChatId, notice = started.Notice }),
        TurnReasoningDelta reasoning => new SSEEventFrame("reasoning", new { delta = reasoning.Delta }),
        TurnTextDelta delta => new SSEEventFrame("delta", new { delta = delta.Delta }),
        TurnToolCall tool => new SSEEventFrame("tool", tool.Call),
        TurnApprovalRequested approval => new SSEEventFrame("approval", new
        {
            approvalId = approval.ApprovalId,
            callId = approval.Call.Id,
            name = approval.Call.Name,
            arguments = approval.Call.Arguments,
            reason = approval.Reason,
            suggestions = approval.Patterns?.Suggestions,
            patternNote = approval.Patterns?.Note
        }),
        TurnApprovalResolved resolved => new SSEEventFrame("approval_resolved", new
        {
            approvalId = resolved.ApprovalId,
            callId = resolved.CallId,
            decision = resolved.Decision
        }),
        TurnToolResult result => new SSEEventFrame("tool_result", new
        {
            id = result.CallId,
            name = result.ToolName,
            output = result.Output,
            isError = result.IsError,
            outcome = result.Outcome,
            durationMs = result.DurationMs
        }),
        TurnContext context => new SSEEventFrame("context", new
        {
            usedTokens = context.Usage.ContextTokens,
            maxTokens = context.MaxTokens,
            outputTokens = context.Usage.OutputTokens,
            outputMs = (long)context.Usage.OutputTime.TotalMilliseconds
        }),
        TurnDone done => new SSEEventFrame("done", done.Response),
        TurnFailed failed => new SSEEventFrame("failed", new { message = failed.Message, code = failed.Code }),
        _ => new SSEEventFrame("message", new { })
    };
}
