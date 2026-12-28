using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// The chat provider list and each chat's choice from it. These requests can carry an API
/// key, so failures are logged by status only, never with a body.
/// </summary>
public sealed partial class ElingApiClient
{
    private const string ProviderRoot = "api/agent/provider";

    public async Task<ApiResult<List<ChatProviderDto>>> GetChatProvidersAsync(CancellationToken cancellationToken = default)
    {
        var result = await CallAsync<List<ChatProviderDto>>("GetChatProviders", HttpMethod.Get, $"{ProviderRoot}/profiles", null, cancellationToken);
        // The list always exists on a backend that knows the route.
        return result.Failure == ApiFailure.NotFound ? result with { Failure = ApiFailure.Unsupported } : result;
    }

    public Task<ApiResult<ChatProviderDto>> CreateChatProviderAsync(ChatProviderChange change, CancellationToken cancellationToken = default) =>
        CallAsync<ChatProviderDto>("CreateChatProvider", HttpMethod.Post, $"{ProviderRoot}/profiles", Body(change), cancellationToken);

    public Task<ApiResult<ChatProviderDto>> UpdateChatProviderAsync(string id, ChatProviderChange change, CancellationToken cancellationToken = default) =>
        CallAsync<ChatProviderDto>("UpdateChatProvider", HttpMethod.Put, ProfileUrl(id), Body(change), cancellationToken);

    public Task<ApiResult<object>> DeleteChatProviderAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<object>("DeleteChatProvider", HttpMethod.Delete, ProfileUrl(id), null, cancellationToken);

    public Task<ApiResult<List<ChatProviderDto>>> SetChatProviderOrderAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default) =>
        CallAsync<List<ChatProviderDto>>("SetChatProviderOrder", HttpMethod.Put, $"{ProviderRoot}/profiles/order", new { ids }, cancellationToken);

    public Task<ApiResult<ModelListDto>> FetchChatProviderModelsAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<ModelListDto>("FetchChatProviderModels", HttpMethod.Post, $"{ProfileUrl(id)}/models", new { }, cancellationToken);

    public Task<ApiResult<ProviderTestResultDto>> TestChatProviderAsync(string id, ChatProviderChange unsaved, CancellationToken cancellationToken = default) =>
        CallAsync<ProviderTestResultDto>("TestChatProvider", HttpMethod.Post, $"{ProfileUrl(id)}/test", Body(unsaved), cancellationToken);

    public Task<ApiResult<ChatProviderStatusDto>> GetChatProviderStatusAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<ChatProviderStatusDto>("GetChatProviderStatus", HttpMethod.Get, $"{ProfileUrl(id)}/status", null, cancellationToken);

    public Task<ApiResult<ClaudeInstallDto>> StartClaudeInstallAsync(CancellationToken cancellationToken = default) =>
        CallInstallAsync("StartClaudeInstall", HttpMethod.Post, new { }, cancellationToken);

    public Task<ApiResult<ClaudeInstallDto>> GetClaudeInstallAsync(CancellationToken cancellationToken = default) =>
        CallInstallAsync("GetClaudeInstall", HttpMethod.Get, null, cancellationToken);

    /// <summary>The route has no id, so "not found" can only mean that the backend is older.</summary>
    private async Task<ApiResult<ClaudeInstallDto>> CallInstallAsync(string operation, HttpMethod method, object? body, CancellationToken cancellationToken)
    {
        var result = await CallAsync<ClaudeInstallDto>(operation, method, $"{ProviderRoot}/claude-code/install", body, cancellationToken);
        return result.Failure == ApiFailure.NotFound ? result with { Failure = ApiFailure.Unsupported } : result;
    }

    public Task<ApiResult<ChatSelectionDto>> GetChatSelectionAsync(string chatId, CancellationToken cancellationToken = default) =>
        CallAsync<ChatSelectionDto>("GetChatSelection", HttpMethod.Get, SelectionUrl(chatId), null, cancellationToken);

    public Task<ApiResult<ChatSelectionDto>> SetChatSelectionAsync(string chatId, string? providerId, string? model, CancellationToken cancellationToken = default) =>
        CallAsync<ChatSelectionDto>("SetChatSelection", HttpMethod.Put, SelectionUrl(chatId), new { providerId, model }, cancellationToken);

    private static string ProfileUrl(string id) => $"{ProviderRoot}/profiles/{Uri.EscapeDataString(id)}";

    private static string SelectionUrl(string chatId) => $"api/agent/chats/{Uri.EscapeDataString(chatId)}/selection";

    private static Dictionary<string, object> Body(ChatProviderChange change)
    {
        var body = new Dictionary<string, object>();
        Add("name", change.Name);
        Add("kind", change.Kind);
        Add("baseUrl", change.BaseUrl);
        Add("model", change.Model);
        Add("apiKey", change.ApiKey);
        Add("programPath", change.ProgramPath);
        Add("enabled", change.Enabled);
        Add("manualContextSizes", change.ManualContextSizes);
        Add("hiddenModels", change.HiddenModels);
        return body;

        void Add(string name, object? value)
        {
            if (value is not null) body[name] = value;
        }
    }

    private async Task<ApiResult<T>> CallAsync<T>(
        string operation,
        HttpMethod method,
        string url,
        object? body,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = GetClient();
            using var request = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType());
            }

            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadResultAsync<T>(operation, response, cancellationToken);
            }

            _logger.LogWarning("{Operation} failed with HTTP {StatusCode}", operation, (int)response.StatusCode);
            var message = await ReadErrorAsync(response, cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.NotFound => new ApiResult<T>(default, ApiFailure.NotFound, message),
                HttpStatusCode.MethodNotAllowed => new ApiResult<T>(default, ApiFailure.Unsupported, message),
                HttpStatusCode.Conflict => new ApiResult<T>(default, ApiFailure.Conflict, message),
                _ => new ApiResult<T>(default, ApiFailure.Rejected, message)
            };
        }
        catch (AccessRefusedException ex)
        {
            _logger.LogWarning(ex, "{Operation} was refused by Cloudflare Access", operation);
            return new ApiResult<T>(default, ApiFailure.AccessRefused, AccessRefusedException.UserMessage);
        }
        catch (AccessRequiredException ex)
        {
            // Reported with the Access failure kind: the page only needs the message to say Access is in the way.
            _logger.LogWarning(ex, "{Operation} is behind Cloudflare Access with no service token", operation);
            return new ApiResult<T>(default, ApiFailure.AccessRefused, AccessRequiredException.UserMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Operation} did not reach the backend", operation);
            return new ApiResult<T>(default, ApiFailure.Unreachable, "Eling on this instance is not reachable.");
        }
    }

    private async Task<ApiResult<T>> ReadResultAsync<T>(string operation, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return new ApiResult<T>(default);
        }

        // An older backend answers an unknown path with the dashboard page and status 200.
        if (response.Content.Headers.ContentType?.MediaType == "text/html")
        {
            _logger.LogWarning("{Operation} was answered with a web page; the backend predates this route", operation);
            return new ApiResult<T>(default, ApiFailure.Unsupported);
        }

        var value = await ReadEnvelopeAsync<T>(response, cancellationToken);
        return value is null && typeof(T) != typeof(object)
            ? new ApiResult<T>(default, ApiFailure.Rejected, "Eling sent an answer this app cannot read.")
            : new ApiResult<T>(value);
    }

    private async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var fallback = $"Eling refused the request (HTTP {(int)response.StatusCode}).";
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String
                && message.GetString() is { Length: > 0 } text
                    ? text
                    : fallback;
        }
        catch (JsonException)
        {
            // Without the exception: its text can quote the body.
            _logger.LogDebug("The error answer was not JSON");
            return fallback;
        }
    }
}
