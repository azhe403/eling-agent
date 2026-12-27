using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The Redis key routes of a connection. Keys and prefixes travel in the query.</summary>
public sealed partial class ElingApiClient
{
    public Task<ApiResult<List<RedisDatabaseDto>>> GetRedisDatabasesAsync(string id, bool refresh, CancellationToken cancellationToken = default) =>
        CallAsync<List<RedisDatabaseDto>>("GetRedisDatabases", HttpMethod.Get, $"{DatabaseUrl(id)}/keys/databases{(refresh ? "?refresh=true" : "")}", null, cancellationToken);

    public Task<ApiResult<RedisPageDto>> GetRedisKeysAsync(
        string id,
        int database,
        string prefix,
        long cursor,
        int pageOffset,
        bool refresh,
        CancellationToken cancellationToken = default) =>
        CallAsync<RedisPageDto>(
            "GetRedisKeys",
            HttpMethod.Get,
            $"{DatabaseUrl(id)}/keys?database={database}&prefix={Uri.EscapeDataString(prefix)}&cursor={cursor}&pageOffset={pageOffset}&pageSize=200{(refresh ? "&refresh=true" : "")}",
            null,
            cancellationToken);

    public Task<ApiResult<RedisInspectDto>> InspectRedisKeyAsync(string id, int database, string key, bool refresh, CancellationToken cancellationToken = default) =>
        CallAsync<RedisInspectDto>("InspectRedisKey", HttpMethod.Get, $"{RedisKeyUrl(id, "inspect", database, "key", key)}{(refresh ? "&refresh=true" : "")}", null, cancellationToken);

    public Task<ApiResult<List<RedisProbeDto>>> ProbeRedisKeysAsync(string id, int database, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
        CallAsync<List<RedisProbeDto>>("ProbeRedisKeys", HttpMethod.Post, $"{DatabaseUrl(id)}/keys/probe", new { database, keys }, cancellationToken);

    public Task<ApiResult<RedisKeyDeletedDto>> DeleteRedisKeyAsync(string id, int database, string key, CancellationToken cancellationToken = default) =>
        CallAsync<RedisKeyDeletedDto>("DeleteRedisKey", HttpMethod.Delete, RedisKeyUrl(id, "delete", database, "key", key), null, cancellationToken);

    /// <summary>The prefix is a glob pattern on the server: the caller escapes it.</summary>
    public Task<ApiResult<RedisPrefixPreviewDto>> PreviewRedisPrefixAsync(string id, int database, string pattern, CancellationToken cancellationToken = default) =>
        CallAsync<RedisPrefixPreviewDto>("PreviewRedisPrefix", HttpMethod.Get, RedisKeyUrl(id, "preview", database, "prefix", pattern), null, cancellationToken);

    public Task<ApiResult<RedisPrefixDeletedDto>> DeleteRedisPrefixAsync(string id, int database, string pattern, CancellationToken cancellationToken = default) =>
        CallAsync<RedisPrefixDeletedDto>("DeleteRedisPrefix", HttpMethod.Delete, RedisKeyUrl(id, "prefix", database, "prefix", pattern), null, cancellationToken);

    public Task<ApiResult<RedisCommandResultDto>> RunRedisCommandAsync(
        string id,
        int database,
        string command,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken = default) =>
        CallAsync<RedisCommandResultDto>("RunRedisCommand", HttpMethod.Post, $"{DatabaseUrl(id)}/keys/command", new { database, command, args }, cancellationToken);

    private static string RedisKeyUrl(
        string id,
        string route,
        int database,
        string name,
        string value) =>
        $"{DatabaseUrl(id)}/keys/{route}?database={database}&{name}={Uri.EscapeDataString(value)}";
}
