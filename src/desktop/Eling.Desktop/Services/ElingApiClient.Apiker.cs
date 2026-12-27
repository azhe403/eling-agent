using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Core.Apiker;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The Apiker workspace: the Playground and what changes the module tree.</summary>
public sealed partial class ElingApiClient
{
    private const string ApikerRoot = "api/apiker";

    public Task<ApiResult<List<ApikerRequestDto>>> GetApikerPlaygroundAsync(CancellationToken cancellationToken = default) =>
        CallAsync<List<ApikerRequestDto>>("GetApikerPlayground", HttpMethod.Get, $"{ApikerRoot}/scratchpad", null, cancellationToken);

    /// <summary>Every folder of the Playground, also the empty ones.</summary>
    public Task<ApiResult<List<string>>> GetApikerPlaygroundFoldersAsync(CancellationToken cancellationToken = default) =>
        CallAsync<List<string>>("GetApikerPlaygroundFolders", HttpMethod.Get, $"{ApikerRoot}/scratchpad/folders", null, cancellationToken);

    public Task<ApiResult<List<string>>> CreateApikerPlaygroundFolderAsync(string folder, CancellationToken cancellationToken = default) =>
        CallAsync<List<string>>("CreateApikerPlaygroundFolder", HttpMethod.Post, $"{ApikerRoot}/scratchpad/folders", new { folder }, cancellationToken);

    /// <summary>A null folder is the top of the Playground.</summary>
    public Task<ApiResult<object>> MoveApikerPlaygroundEntryAsync(string id, string? folder, CancellationToken cancellationToken = default) =>
        CallAsync<object>("MoveApikerPlaygroundEntry", HttpMethod.Put, $"{RequestUrl(id, true)}/folder", new { folder }, cancellationToken);

    public Task<ApiResult<ApikerModuleDto>> CreateApikerModuleAsync(string name, string? parentId, CancellationToken cancellationToken = default) =>
        CallAsync<ApikerModuleDto>("CreateApikerModule", HttpMethod.Post, $"{ApikerRoot}/modules", new { name, parentId }, cancellationToken);

    /// <summary>Deletes the module with every module, request, environment and source below it.</summary>
    public Task<ApiResult<object>> DeleteApikerModuleAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<object>("DeleteApikerModule", HttpMethod.Delete, $"{ApikerRoot}/modules/{Uri.EscapeDataString(id)}", null, cancellationToken);

    /// <summary>Saves a curl command as a request, in the Playground when there is no module.</summary>
    public Task<ApiResult<ApikerRequestDto>> ImportApikerCurlAsync(
        string? moduleId,
        string? folder,
        string name,
        string command,
        CancellationToken cancellationToken = default) =>
        CallAsync<ApikerRequestDto>(
            "ImportApikerCurl",
            HttpMethod.Post,
            moduleId is null ? $"{ApikerRoot}/scratchpad" : $"{ApikerRoot}/modules/{Uri.EscapeDataString(moduleId)}/requests/curl",
            new { name, command, folder },
            cancellationToken);

    public Task<ApiResult<ApikerRequestDto>> RenameApikerRequestAsync(string id, string name, CancellationToken cancellationToken = default) =>
        CallAsync<ApikerRequestDto>("RenameApikerRequest", HttpMethod.Put, $"{RequestUrl(id, false)}/name", new { name }, cancellationToken);

    public Task<ApiResult<ApikerRequestDto>> DuplicateApikerRequestAsync(string id, bool isPlayground, CancellationToken cancellationToken = default) =>
        CallAsync<ApikerRequestDto>("DuplicateApikerRequest", HttpMethod.Post, $"{RequestUrl(id, isPlayground)}/duplicate", null, cancellationToken);

    public Task<ApiResult<object>> DeleteApikerRequestAsync(string id, bool isPlayground, CancellationToken cancellationToken = default) =>
        CallAsync<object>("DeleteApikerRequest", HttpMethod.Delete, RequestUrl(id, isPlayground), null, cancellationToken);

    /// <summary>Makes a request of a source a manual one, which no reimport changes.</summary>
    public Task<ApiResult<ApikerRequestDto>> DetachApikerRequestAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<ApikerRequestDto>("DetachApikerRequest", HttpMethod.Post, $"{RequestUrl(id, false)}/detach", null, cancellationToken);

    /// <summary>Puts back what the source last declared for the request.</summary>
    public Task<ApiResult<ApikerRequestDto>> RevertApikerRequestAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<ApikerRequestDto>("RevertApikerRequest", HttpMethod.Post, $"{RequestUrl(id, false)}/revert", null, cancellationToken);

    /// <summary>
    /// Runs a stored request with this run's values; the server applies the environment and never returns
    /// its headers. Null when the backend could not be asked.
    /// </summary>
    public async Task<ApikerRunResult?> RunApikerRequestAsync(ApikerRunPayload payload, CancellationToken cancellationToken = default) =>
        (await CallAsync<ApikerRunResult>("RunApikerRequest", HttpMethod.Post, $"{ApikerRoot}/run", payload, cancellationToken)).Value;

    /// <summary>The same resolution a run performs, as a curl command.</summary>
    public Task<ApiResult<ApikerCurlDto>> GetApikerCurlAsync(ApikerRunPayload payload, CancellationToken cancellationToken = default) =>
        CallAsync<ApikerCurlDto>("GetApikerCurl", HttpMethod.Post, $"{ApikerRoot}/run/curl", payload, cancellationToken);

    private static string RequestUrl(string id, bool isPlayground) =>
        $"{ApikerRoot}/{(isPlayground ? "scratchpad" : "requests")}/{Uri.EscapeDataString(id)}";
}
