using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The read-only Elasticsearch routes of a connection.</summary>
public sealed partial class ElingApiClient
{
    public Task<ApiResult<List<EsIndexDto>>> GetEsIndicesAsync(string id, bool includeSystem, CancellationToken cancellationToken = default) =>
        CallAsync<List<EsIndexDto>>("GetEsIndices", HttpMethod.Get, $"{DatabaseUrl(id)}/es/indices{(includeSystem ? "?includeSystem=true" : "")}", null, cancellationToken);

    public Task<ApiResult<EsIndexDetailDto>> GetEsIndexAsync(string id, string index, CancellationToken cancellationToken = default) =>
        CallAsync<EsIndexDetailDto>("GetEsIndex", HttpMethod.Get, $"{DatabaseUrl(id)}/es/index?index={Uri.EscapeDataString(index)}", null, cancellationToken);

    /// <summary>The query holds index, q, start, end, field, filters and logic; empty values are left out.</summary>
    public Task<ApiResult<EsSearchDto>> GetEsDocumentsAsync(
        string id,
        IReadOnlyDictionary<string, string> query,
        int from,
        int size,
        CancellationToken cancellationToken = default) =>
        CallAsync<EsSearchDto>("GetEsDocuments", HttpMethod.Get, $"{DatabaseUrl(id)}/es/documents?{EsQuery(query)}&from={from}&size={size}", null, cancellationToken);

    public Task<ApiResult<EsHistogramDto>> GetEsHistogramAsync(
        string id,
        IReadOnlyDictionary<string, string> query,
        int buckets,
        CancellationToken cancellationToken = default) =>
        CallAsync<EsHistogramDto>("GetEsHistogram", HttpMethod.Get, $"{DatabaseUrl(id)}/es/histogram?{EsQuery(query)}&buckets={buckets}", null, cancellationToken);

    public Task<ApiResult<EsSearchDto>> SearchEsAsync(
        string id,
        string index,
        int size,
        JsonElement? query,
        JsonElement? aggs,
        CancellationToken cancellationToken = default) =>
        CallAsync<EsSearchDto>("SearchEs", HttpMethod.Post, $"{DatabaseUrl(id)}/es/search", new { index, size, query, aggs }, cancellationToken);

    /// <summary>The document counts of explicit index names, counted on demand for one opened family.</summary>
    public Task<ApiResult<EsDocCountsDto>> GetEsDocCountsAsync(string id, IReadOnlyList<string> indices, CancellationToken cancellationToken = default) =>
        CallAsync<EsDocCountsDto>("GetEsDocCounts", HttpMethod.Post, $"{DatabaseUrl(id)}/es/counts", new { indices }, cancellationToken);

    public Task<ApiResult<EsCountDto>> CountEsAsync(string id, string index, JsonElement? query, CancellationToken cancellationToken = default) =>
        CallAsync<EsCountDto>("CountEs", HttpMethod.Post, $"{DatabaseUrl(id)}/es/count", new { index, query }, cancellationToken);

    private static string EsQuery(IReadOnlyDictionary<string, string> query) =>
        string.Join("&", query.Where(pair => pair.Value.Length > 0).Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
}
