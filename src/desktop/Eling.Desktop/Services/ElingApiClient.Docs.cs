using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The document catalog of the backend.</summary>
public sealed partial class ElingApiClient
{
    private const string DocsRoot = "api/docs";

    /// <param name="roots">The workspaces to list; none means all.</param>
    /// <param name="kind">Spec, Plan, Doc or Scratch; null means all.</param>
    public async Task<ApiResult<DocListDto>> GetDocsAsync(
        IReadOnlyList<string> roots,
        string? kind,
        string topic,
        string sort,
        string order,
        int limit,
        int offset,
        CancellationToken cancellationToken = default)
    {
        var url = $"{DocsRoot}?limit={limit}&offset={offset}&sort={sort}&order={order}";
        if (kind is not null) url += $"&kind={kind}";
        if (topic.Length > 0) url += $"&topic={Uri.EscapeDataString(topic)}";
        url += string.Concat(roots.Select(root => $"&workspace={Uri.EscapeDataString(root)}"));
        var result = await CallAsync<DocListDto>("GetDocs", HttpMethod.Get, url, null, cancellationToken);
        // The list always exists on a backend that knows the route.
        return result.Failure == ApiFailure.NotFound ? result with { Failure = ApiFailure.Unsupported } : result;
    }

    public Task<ApiResult<DocReadDto>> GetDocAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<DocReadDto>("GetDoc", HttpMethod.Get, $"{DocsRoot}/{Uri.EscapeDataString(id)}", null, cancellationToken);

    /// <param name="root">The workspace to save in; null leaves the choice to the backend.</param>
    public Task<ApiResult<DocItemDto>> CreateDocAsync(DocSaveDto doc, string? root, CancellationToken cancellationToken = default)
    {
        var url = root is null ? DocsRoot : $"{DocsRoot}?workspace={Uri.EscapeDataString(root)}";
        return CallAsync<DocItemDto>("CreateDoc", HttpMethod.Post, url, doc, cancellationToken);
    }

    public Task<ApiResult<object>> ArchiveDocAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<object>("ArchiveDoc", HttpMethod.Delete, $"{DocsRoot}/{Uri.EscapeDataString(id)}", null, cancellationToken);

    public Task<ApiResult<object>> ReindexDocsAsync(CancellationToken cancellationToken = default) =>
        CallAsync<object>("ReindexDocs", HttpMethod.Post, $"{DocsRoot}/reindex", null, cancellationToken);
}
