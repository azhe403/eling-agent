using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Eling.Core.Database;

namespace Eling.Backend.Database;

/// <summary>
/// Calls the RabbitMQ management HTTP API with the credentials stored in the
/// connection string. Every vhost and queue name is percent-encoded as one path
/// segment, so the default vhost <c>/</c> travels as <c>%2F</c>. Errors carry the
/// broker's status and reason only: never the credentials, never a payload.
/// </summary>
public sealed class RabbitMqManagementService : IRabbitMqManagementService
{
    public const string HttpClientName = "RabbitMqManagement";
    public const int MaxPeekCount = 50;
    public const int MaxConsumeCount = 10;
    public const int MaxPeekPayloadBytes = 65536;
    public const int MaxPublishPayloadBytes = 65536;

    private const string DefaultExchange = "amq.default";
    private const int MaxReasonLength = 200;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly IHttpClientFactory _rabbitMqHttpClientFactory;

    public RabbitMqManagementService(IHttpClientFactory httpClientFactory)
    {
        _rabbitMqHttpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    }

    public async Task<IReadOnlyList<RabbitMqVhostInfo>> ListVhostsAsync(DatabaseConnection connection, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, connection, "/api/vhosts", null, ct);
        return EnumerateItems(doc)
            .Select(item => new RabbitMqVhostInfo(ReadString(item, "name")))
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<RabbitMqQueueInfo>> ListQueuesAsync(DatabaseConnection connection, string vhost, CancellationToken ct)
    {
        RequireName(vhost, nameof(vhost));
        using var doc = await SendAsync(HttpMethod.Get, connection, $"/api/queues/{Segment(vhost)}", null, ct, vhost);
        return EnumerateItems(doc)
            .Select(ReadQueue)
            .OrderBy(q => q.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<RabbitMqExchangeInfo>> ListExchangesAsync(DatabaseConnection connection, string vhost, CancellationToken ct)
    {
        RequireName(vhost, nameof(vhost));
        using var doc = await SendAsync(HttpMethod.Get, connection, $"/api/exchanges/{Segment(vhost)}", null, ct, vhost);
        return EnumerateItems(doc)
            .Select(item => new RabbitMqExchangeInfo(
                ReadString(item, "vhost"),
                ReadString(item, "name"),
                ReadString(item, "type"),
                ReadBool(item, "durable"),
                ReadBool(item, "auto_delete"),
                ReadBool(item, "internal")))
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<RabbitMqQueueDetail> InspectQueueAsync(DatabaseConnection connection, string vhost, string queue, CancellationToken ct)
    {
        RequireName(vhost, nameof(vhost));
        RequireName(queue, nameof(queue));
        var path = QueuePath(vhost, queue);

        using var queueDoc = await SendAsync(HttpMethod.Get, connection, path, null, ct, vhost);
        var root = queueDoc.RootElement;
        var info = ReadQueue(root);
        var arguments = root.TryGetProperty("arguments", out var args) ? args.Clone() : EmptyObject();

        using var bindingDoc = await SendAsync(HttpMethod.Get, connection, $"{path}/bindings", null, ct, vhost);
        var bindings = EnumerateItems(bindingDoc)
            .Select(item => new RabbitMqBindingInfo(
                ReadString(item, "source"),
                ReadString(item, "destination_type"),
                ReadString(item, "destination"),
                ReadString(item, "routing_key")))
            .ToList();

        return new RabbitMqQueueDetail(info, arguments, bindings);
    }

    public Task<IReadOnlyList<RabbitMqPeekedMessage>> PeekAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        int count,
        int maxPayloadBytes,
        CancellationToken ct) =>
        // Peek always requeues: every message stays on the queue, marked redelivered.
        ReadMessagesAsync(connection, vhost, queue, count, maxPayloadBytes, MaxPeekCount, "ack_requeue_true", ct);

    public async Task<IReadOnlyList<RabbitMqPeekedMessage>> ConsumeAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        int count,
        int maxPayloadBytes,
        CancellationToken ct)
    {
        // The permission check comes first: a refused consume never reaches the broker.
        if (!connection.AllowRabbitMqConsume)
        {
            throw new InvalidOperationException(RabbitMqRequirement.ConsumeNotPermitted);
        }

        if (connection.ReadOnly)
        {
            throw new InvalidOperationException("connection is read-only; consume is refused");
        }

        // Removes the messages from the queue: a plain ack, no requeue.
        return await ReadMessagesAsync(connection, vhost, queue, count, maxPayloadBytes, MaxConsumeCount, "ack", ct);
    }

    /// <summary>The count and payload cap of a read; shared with the write tools so a bad argument never reaches a person.</summary>
    internal static void ValidateReadLimits(int count, int maxPayloadBytes, int maxCount)
    {
        if (count < 1 || count > maxCount)
        {
            throw new ArgumentException($"count must be between 1 and {maxCount}.", nameof(count));
        }

        if (maxPayloadBytes < 1 || maxPayloadBytes > MaxPeekPayloadBytes)
        {
            throw new ArgumentException($"maxPayloadBytes must be between 1 and {MaxPeekPayloadBytes}.", nameof(maxPayloadBytes));
        }
    }

    private async Task<IReadOnlyList<RabbitMqPeekedMessage>> ReadMessagesAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        int count,
        int maxPayloadBytes,
        int maxCount,
        string ackMode,
        CancellationToken ct)
    {
        RequireName(vhost, nameof(vhost));
        RequireName(queue, nameof(queue));
        ValidateReadLimits(count, maxPayloadBytes, maxCount);

        var body = new
        {
            count,
            ackmode = ackMode,
            encoding = "auto",
            truncate = maxPayloadBytes,
        };

        using var doc = await SendAsync(HttpMethod.Post, connection, $"{QueuePath(vhost, queue)}/get", body, ct, vhost);
        return EnumerateItems(doc)
            .Select(item =>
            {
                var bytes = ReadInt(item, "payload_bytes");
                return new RabbitMqPeekedMessage(
                    ReadString(item, "exchange"),
                    ReadString(item, "routing_key"),
                    ReadBool(item, "redelivered"),
                    ReadString(item, "payload_encoding"),
                    bytes,
                    bytes > maxPayloadBytes,
                    ReadString(item, "payload"));
            })
            .ToList();
    }

    public Task<RabbitMqPublishResult> PublishToQueueAsync(
        DatabaseConnection connection,
        string vhost,
        string queue,
        string jsonPayload,
        CancellationToken ct)
    {
        RequireName(queue, nameof(queue));
        // The default exchange routes by queue name, so the routing key is the queue.
        return PublishAsync(connection, vhost, DefaultExchange, queue, "queue", queue, jsonPayload, ct);
    }

    public Task<RabbitMqPublishResult> PublishToExchangeAsync(
        DatabaseConnection connection,
        string vhost,
        string exchange,
        string routingKey,
        string jsonPayload,
        CancellationToken ct)
    {
        RequireName(exchange, nameof(exchange));
        return PublishAsync(connection, vhost, exchange, routingKey, "exchange", exchange, jsonPayload, ct);
    }

    private async Task<RabbitMqPublishResult> PublishAsync(
        DatabaseConnection connection,
        string vhost,
        string exchange,
        string routingKey,
        string targetKind,
        string target,
        string jsonPayload,
        CancellationToken ct)
    {
        // The permission check comes first: a refused publish reveals nothing about the payload.
        if (!connection.AllowRabbitMqPublish)
        {
            throw new InvalidOperationException(RabbitMqRequirement.PublishNotPermitted);
        }

        if (connection.ReadOnly)
        {
            throw new InvalidOperationException("connection is read-only; publish is refused");
        }

        RequireName(vhost, nameof(vhost));
        ValidateJsonPayload(jsonPayload);

        var body = new
        {
            properties = new { content_type = "application/json" },
            routing_key = routingKey,
            payload = jsonPayload,
            payload_encoding = "string",
        };

        using var doc = await SendAsync(HttpMethod.Post, connection, $"/api/exchanges/{Segment(vhost)}/{Segment(exchange)}/publish", body, ct, vhost);
        var routed = ReadBool(doc.RootElement, "routed");
        return new RabbitMqPublishResult(vhost, targetKind, target, routed);
    }

    internal static void ValidateJsonPayload(string jsonPayload)

    {
        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            throw new ArgumentException("payload must not be blank.", nameof(jsonPayload));
        }

        if (Encoding.UTF8.GetByteCount(jsonPayload) > MaxPublishPayloadBytes)
        {
            throw new ArgumentException($"payload must be at most {MaxPublishPayloadBytes} bytes of UTF-8.", nameof(jsonPayload));
        }

        try
        {
            using var _ = JsonDocument.Parse(jsonPayload);
        }
        catch (JsonException)
        {
            throw new ArgumentException("payload must be valid JSON.", nameof(jsonPayload));
        }
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method,
        DatabaseConnection connection,
        string path,
        object? body,
        CancellationToken ct,
        string? vhost = null)
    {
        var fields = DatabaseConnectionStringFactory.Parse(DatabaseProvider.RabbitMq, connection.ConnectionString)
            ?? throw new RabbitMqApiException(null, "the stored connection string is not readable as RabbitMQ");

        var baseUri = BaseUri(connection.ConnectionString);
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{fields.Username ?? string.Empty}:{fields.Password ?? string.Empty}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        var client = _rabbitMqHttpClientFactory.CreateClient(HttpClientName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, timeout.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new RabbitMqApiException(null, DescribeUnreachable(baseUri, ex));
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RabbitMqApiException(null, DescribeTimeout(baseUri));
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new RabbitMqApiException(status, DescribeFailure(status, text, vhost));
            }

            return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "null" : text);
        }
    }

    /// <summary>The management endpoint without its userinfo: scheme, host, port and a root path.</summary>
    private static Uri BaseUri(string connectionString)
    {
        var builder = new UriBuilder(connectionString)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Path = "/",
            Query = string.Empty,
        };
        return builder.Uri;
    }

    /// <summary>Host and port of the endpoint; the userinfo is never part of it.</summary>
    private static string Endpoint(Uri baseUri) => $"{baseUri.Host}:{baseUri.Port}";

    private static string DescribeUnreachable(Uri baseUri, Exception ex) =>
        $"rabbitmq is unreachable at {Endpoint(baseUri)} ({TransportCause(ex)}){AmqpPortHint(baseUri)}";

    private static string DescribeTimeout(Uri baseUri) =>
        $"rabbitmq did not answer in time at {Endpoint(baseUri)}{AmqpPortHint(baseUri)}";

    /// <summary>The AMQP ports speak a binary protocol, so an HTTP request to them is reset: say which port is needed.</summary>
    private static string AmqpPortHint(Uri baseUri) =>
        baseUri.Port is 5672 or 5671
            ? $"; port {baseUri.Port} is the AMQP port: the HTTP management API is needed, usually port 15672"
            : string.Empty;

    /// <summary>A fixed phrase for the cause; the raw message can name the address, so it is only matched, never shown.</summary>
    private static string TransportCause(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket)
            {
                return socket.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => "connection refused",
                    SocketError.ConnectionReset => "connection reset by peer",
                    SocketError.HostNotFound or SocketError.TryAgain => "host name not found",
                    SocketError.TimedOut => "timed out",
                    _ => "network error",
                };
            }

            if (current.Message.Contains("reset", StringComparison.OrdinalIgnoreCase)) return "connection reset by peer";
            if (current.Message.Contains("refused", StringComparison.OrdinalIgnoreCase)) return "connection refused";
        }

        return "network error";
    }

    /// <summary>RabbitMQ answers 401 for a vhost the user cannot reach, so a vhost-scoped failure names the vhost.</summary>
    private static string DescribeFailure(int status, string text, string? vhost)
    {
        if (status is 401 or 403)
        {
            return vhost is null
                ? $"rabbitmq rejected the credentials ({status})"
                : $"vhost '{vhost}' is not accessible to this user ({status}): it may not exist, or this user has no access to it; use rmq_list with kind=vhosts to see the vhosts this user can use";
        }


        var reason = ReadReason(text);
        return reason is null
            ? $"rabbitmq answered with status {status}"
            : $"rabbitmq answered with status {status}: {reason}";
    }

    private static string? ReadReason(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var reason = ReadString(doc.RootElement, "reason");
            if (reason.Length == 0) return null;
            return reason.Length > MaxReasonLength ? reason[..MaxReasonLength] : reason;
        }
        catch (JsonException)
        {
            // A non-JSON error body has no reason to show; the status alone is the detail.
            return null;
        }
    }

    private static string QueuePath(string vhost, string queue) =>
        $"/api/queues/{Segment(vhost)}/{Segment(queue)}";

    private static string Segment(string name) => Uri.EscapeDataString(name);

    private static void RequireName(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{parameter} must not be blank.", parameter);
        }
    }

    private static IEnumerable<JsonElement> EnumerateItems(JsonDocument doc) =>
        doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray()
            : [];

    private static RabbitMqQueueInfo ReadQueue(JsonElement item) => new(
        ReadString(item, "vhost"),
        ReadString(item, "name"),
        ReadNullableString(item, "type"),
        ReadNullableString(item, "state"),
        ReadBool(item, "durable"),
        ReadBool(item, "auto_delete"),
        ReadLong(item, "messages"),
        ReadLong(item, "messages_ready"),
        ReadLong(item, "messages_unacknowledged"),
        (int)ReadLong(item, "consumers"));

    private static JsonElement EmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    private static string ReadString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string? ReadNullableString(JsonElement item, string name)
    {
        var value = ReadString(item, name);
        return value.Length == 0 ? null : value;
    }

    private static bool ReadBool(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long ReadLong(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : 0;

    private static int ReadInt(JsonElement item, string name) => (int)Math.Min(ReadLong(item, name), int.MaxValue);
}
