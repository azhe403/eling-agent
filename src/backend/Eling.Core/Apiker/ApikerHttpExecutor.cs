using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Apiker;

/// <summary>
/// Sends one resolved request with caps, manual redirects, per-hop host rules,
/// and cross-host credential stripping. Response bodies are capped; binary
/// bodies are reported as metadata. Logs never include a query string.
/// </summary>
public sealed class ApikerHttpExecutor
{
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    private readonly HttpClient _client;
    private readonly ILogger<ApikerHttpExecutor>? _logger;

    public ApikerHttpExecutor(ILogger<ApikerHttpExecutor>? logger = null)
    {
        _client = Shared;
        _logger = logger;
    }

    public ApikerHttpExecutor(HttpMessageHandler handler, ILogger<ApikerHttpExecutor>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _client = new HttpClient(handler, disposeHandler: true);
        _logger = logger;
    }

    public async Task<ApikerRunResult> SendAsync(
        ApikerResolvedRequest request,
        ApikerConfig config,
        int? timeoutMs,
        int? maxResponseBodyBytes,
        int? maxRedirects,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(config);

        var timeout = Math.Clamp(timeoutMs ?? config.DefaultTimeoutSeconds * 1000, 1000, 600000);
        var cap = Math.Clamp(maxResponseBodyBytes ?? config.MaxResponseBodyBytes, 1024, 10485760);
        var redirectLimit = Math.Clamp(maxRedirects ?? config.MaxRedirects, 0, 20);
        var policy = ApikerHostPolicy.FromConfig(config);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var url = request.Url;
            var method = request.Method;
            var body = request.Body;
            var headers = new List<ApikerHeader>(request.Headers);
            var redirects = 0;

            while (true)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("http" or "https"))
                {
                    return Failure("invalid_argument", "url must be absolute http or https", stopwatch);
                }
                if (!policy.Allows(uri.Host))
                {
                    _logger?.LogWarning("Apiker request refused for host {Host}", uri.Host);
                    return Failure("host_not_allowed", "host is blocked or not in the allow-list", stopwatch);
                }

                using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutSource.CancelAfter(timeout);
                using var message = new HttpRequestMessage(new HttpMethod(method), uri);
                foreach (var header in headers)
                    message.Headers.TryAddWithoutValidation(header.Name, header.Value);
                if (body is not null) message.Content = new StringContent(body, Encoding.UTF8);

                using var response = await _client.SendAsync(message, timeoutSource.Token);

                if (IsRedirect(response.StatusCode) && response.Headers.Location is not null)
                {
                    if (redirects >= redirectLimit)
                    {
                        var capped = await ReadBodyAsync(response, cap, ct);
                        return new ApikerRunResult(true, (int)response.StatusCode, response.ReasonPhrase ?? "",
                            ProjectHeaders(response), capped.Text, capped.IsBinary, capped.Truncated, stopwatch.ElapsedMilliseconds, false, null, null);
                    }

                    var next = new Uri(uri, response.Headers.Location);
                    if (!string.Equals(uri.Host, next.Host, StringComparison.OrdinalIgnoreCase))
                    {
                        headers.RemoveAll(h => h.Name is "Authorization" or "Cookie" or "Proxy-Authorization");
                    }
                    if (response.StatusCode is HttpStatusCode.SeeOther ||
                        (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found &&
                         !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)))
                    {
                        method = "GET";
                        body = null;
                    }
                    url = next.ToString();
                    redirects++;
                    continue;
                }

                var read = await ReadBodyAsync(response, cap, ct);
                _logger?.LogInformation("Apiker {Method} {Host}{Path} -> {Status} ({Duration} ms, timedOut: false)",
                    method, uri.Host, uri.AbsolutePath, (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
                return new ApikerRunResult(true, (int)response.StatusCode, response.ReasonPhrase ?? "",
                    ProjectHeaders(response), read.Text, read.IsBinary, read.Truncated, stopwatch.ElapsedMilliseconds, false, null, null);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger?.LogWarning("Apiker request timed out");
            return Failure("request_failed", "the request timed out", stopwatch, timedOut: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException)
        {
            _logger?.LogWarning(ex, "Apiker request failed");
            return Failure("request_failed", ex.Message, stopwatch);
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static async Task<ApikerBodyRead> ReadBodyAsync(
        HttpResponseMessage response, int cap, CancellationToken ct)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        var truncated = bytes.Length > cap;
        var slice = truncated ? bytes.AsSpan(0, cap).ToArray() : bytes;
        try
        {
            var strict = new UTF8Encoding(false, true);
            var text = strict.GetString(slice);
            if (text.Contains('\0')) return new ApikerBodyRead(null, true, truncated);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
                JsonNode.Parse(text) is JsonNode node)
            {
                text = node.ToJsonString();
            }
            return new ApikerBodyRead(text, false, truncated);
        }
        catch (DecoderFallbackException)
        {
            return new ApikerBodyRead(null, true, truncated);
        }
        catch (JsonException)
        {
            return new ApikerBodyRead(new string(slice.Select(b => (char)b).ToArray()), false, truncated);
        }
    }

    private static IReadOnlyDictionary<string, string> ProjectHeaders(HttpResponseMessage response)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers) result[header.Key] = string.Join(",", header.Value);
        foreach (var header in response.Content.Headers) result[header.Key] = string.Join(",", header.Value);
        return result;
    }

    private ApikerRunResult Failure(string code, string message, Stopwatch stopwatch, bool timedOut = false) =>
        new(false, 0, "", new Dictionary<string, string>(), null, false, false,
            stopwatch.ElapsedMilliseconds, timedOut, message, code);
}
