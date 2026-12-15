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

    private static readonly HashSet<string> CredentialHeaders =
        new(StringComparer.OrdinalIgnoreCase) { "Authorization", "Cookie", "Proxy-Authorization" };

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
        // Response body cap: a positive value raises or lowers the byte cap (minimum 1 KB,
        // no hard upper bound); <= 0 means no limit. Null per request falls back to config.
        var requestedCap = maxResponseBodyBytes ?? config.MaxResponseBodyBytes;
        var cap = requestedCap <= 0 ? int.MaxValue : Math.Max(1024, requestedCap);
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
                using var content = BuildContent(body, request.BodyType, request.FormFields);
                if (content is not null) message.Content = content;
                foreach (var header in headers)
                {
                    // .NET refuses content headers such as Content-Type on the request
                    // itself, so those go on the body and replace its default.
                    if (message.Headers.TryAddWithoutValidation(header.Name, header.Value) || message.Content is null)
                        continue;
                    message.Content.Headers.Remove(header.Name);
                    message.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
                }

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
                        headers.RemoveAll(h => CredentialHeaders.Contains(h.Name));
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
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException
            or IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Apiker request failed");
            return Failure("request_failed", ex.Message, stopwatch);
        }
    }

    // The content the body kind asks for. A null kind is data from before form
    // bodies and keeps the old guess: JSON when the text parses, else text.
    private static HttpContent? BuildContent(
        string? body, ApikerBodyType? bodyType, IReadOnlyList<ApikerFormField>? formFields)
    {
        var fields = formFields?.Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Name)).ToList() ?? [];
        switch (bodyType)
        {
            case ApikerBodyType.Multipart when fields.Count > 0:
                var multipart = new MultipartFormDataContent();
                foreach (var field in fields)
                {
                    if (field.IsFile)
                        multipart.Add(new StreamContent(File.OpenRead(field.Value)),
                            field.Name, Path.GetFileName(field.Value));
                    else
                        multipart.Add(new StringContent(field.Value), field.Name);
                }
                return multipart;
            case ApikerBodyType.UrlEncoded when fields.Count > 0:
                return new FormUrlEncodedContent(
                    fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
            case ApikerBodyType.UrlEncoded:
                return body is null ? null : new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
            case ApikerBodyType.Json:
                return body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
            case ApikerBodyType.Text:
                return body is null ? null : new StringContent(body, Encoding.UTF8, "text/plain");
            case ApikerBodyType.Multipart:
                // No fields: no parts exist, and a boundary cannot be invented for raw text.
                return body is null ? null : new StringContent(body, Encoding.UTF8, "text/plain");
            default:
                return body is null ? null : new StringContent(body, Encoding.UTF8, LooksLikeJson(body) ? "application/json" : "text/plain");
        }
    }

    private static bool LooksLikeJson(string body)
    {
        var trimmed = body.AsSpan().TrimStart();
        if (trimmed.IsEmpty || trimmed[0] is not ('{' or '[')) return false;
        try
        {
            using var _ = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            return false;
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
            // Keep the body verbatim; pretty-printing is a client-side display choice.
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
