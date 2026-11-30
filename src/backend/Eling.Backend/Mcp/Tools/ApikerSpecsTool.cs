using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerSpecsTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerSpecsTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_specs"), Description("List imported Apiker spec sources with schedule status. Ids, names and status only — no payload, headers, or environment values.")]
    public Task<IReadOnlyList<ApikerSpecProjection>> SpecsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ApikerSpecProjection>>(
            _jsonApikerStore.GetSnapshot().SpecSources.Select(s => new ApikerSpecProjection(
                s.Id,
                s.Title ?? s.Id,
                s.OperationCount,
                s.ScheduleEnabled,
                s.LastStatus,
                s.NextRunAt)).ToList());
}
