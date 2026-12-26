using System.Net;
using System.Text.Json;
using Eling.Backend.Agent.Services.Claude;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Eling.Backend.Endpoints;

/// <summary>
/// The MCP server that Claude Code asks for permission. It is outside <c>/api</c>, which the dashboard's
/// development server forwards for others, and it answers only local programs that know a running turn's secret.
/// </summary>
public static class ClaudePermissionEndpoints
{
    public const string Path = "/internal/claude-code/permission";
    public const string ToolName = "approve";

    private const string BearerPrefix = "Bearer ";
    private const string ProtocolVersionHeader = "Mcp-Protocol-Version";

    /// <summary>Claude Code or a proxy can close a connection that stays silent while the user thinks.</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(30);

    private static readonly string[] ForwardingHeaders = ["Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Real-IP"];

    private static readonly JsonElement InputSchema = JsonElement.Parse(
        """
        {
          "type": "object",
          "required": ["tool_name", "input", "tool_use_id"],
          "properties": {
            "tool_name": { "type": "string" },
            "input": { "type": "object" },
            "tool_use_id": { "type": "string" }
          }
        }
        """);

    public static IEndpointRouteBuilder MapClaudePermissionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, HandleAsync).ExcludeFromDescription();
        // No stream without a request, and no session to delete.
        app.MapMethods(Path, [HttpMethods.Get, HttpMethods.Delete], () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed))
            .ExcludeFromDescription();
        return app;
    }

    private static async Task HandleAsync(HttpContext context, ClaudePermissionRegistry registry, ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger(typeof(ClaudePermissionEndpoints));
        var ct = context.RequestAborted;
        if (!IsLocal(context))
        {
            logger.LogWarning("A Claude Code permission request that is not from this computer was refused");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (ReadSecret(context.Request) is not { } secret || registry.Find(secret) is not { } permissions)
        {
            logger.LogWarning("A Claude Code permission request without a valid secret was refused");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (await ReadMessageAsync(context.Request, logger, ct) is not { } message)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (context.Request.Headers[ProtocolVersionHeader].FirstOrDefault() is { Length: > 0 } version)
        {
            message.Context = new JsonRpcMessageContext { ProtocolVersion = version };
        }

        // One server for each request: there is no session to keep, and nothing is shared between turns.
        // It gets no logger, because the library would log the content of the requests.
        await using var transport = new StreamableHttpServerTransport { Stateless = true };
        await using var server = McpServer.Create(transport, CreateOptions(permissions, ct));
        var running = server.RunAsync(ct);
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache,no-store";
        try
        {
            if (!await transport.HandlePostRequestAsync(message, context.Response.Body, ct))
            {
                context.Response.ContentType = null;
                context.Response.StatusCode = StatusCodes.Status202Accepted;
            }

            await transport.DisposeAsync();
            await running;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Claude Code closed a permission request");
        }
    }

    private static McpServerOptions CreateOptions(ClaudeTurnPermissions permissions, CancellationToken requestToken) => new()
    {
        ServerInfo = new Implementation { Name = "eling", Version = "1.0.0" },
        Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
        Handlers = new McpServerHandlers
        {
            ListToolsHandler = ListToolsAsync,
            CallToolHandler = async (request, ct) =>
            {
                if (request.Params?.Name != ToolName)
                {
                    throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
                }

                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct, requestToken);
                try
                {
                    var decision = permissions.DecideAsync(request.Params.Arguments, waiting.Token);
                    var count = 0;
                    while (request.Params.ProgressToken is { } progress
                        && await Task.WhenAny(decision, Task.Delay(ProgressInterval, waiting.Token)) != decision
                        && !waiting.IsCancellationRequested)
                    {
                        await request.Server.NotifyProgressAsync(progress, new ProgressNotificationValue { Progress = ++count }, cancellationToken: waiting.Token);
                    }

                    return new CallToolResult { Content = [new TextContentBlock { Text = await decision }] };
                }
                finally
                {
                    // Without this, a question would stay open when sending the progress fails.
                    await waiting.CancelAsync();
                }
            }
        }
    };

    private static ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> request, CancellationToken ct) =>
        ValueTask.FromResult(new ListToolsResult
        {
            Tools = [new Tool { Name = ToolName, Description = "Asks the user of Eling to allow a tool call.", InputSchema = InputSchema }]
        });

    /// <summary>A forwarded request comes from this computer too, but its sender may not.</summary>
    private static bool IsLocal(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } remote
        && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote)
        && !ForwardingHeaders.Any(context.Request.Headers.ContainsKey);

    private static string? ReadSecret(HttpRequest request) =>
        request.Headers.Authorization is [{ } value] && value.StartsWith(BearerPrefix, StringComparison.Ordinal)
            ? value[BearerPrefix.Length..]
            : null;

    private static async Task<JsonRpcMessage?> ReadMessageAsync(HttpRequest request, ILogger logger, CancellationToken ct)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<JsonRpcMessage>(request.Body, McpJsonUtilities.DefaultOptions, ct);
        }
        catch (JsonException ex)
        {
            // Without the exception itself, whose text can quote the request.
            logger.LogWarning("A Claude Code permission request is not a JSON-RPC message ({Reason})", ex.GetType().Name);
            return null;
        }
    }
}
