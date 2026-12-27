using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The suggestions of the audit trail filters.</summary>
public sealed partial class ElingApiClient
{
    public Task<ApiResult<AuditFilterValuesDto>> GetAuditFiltersAsync(string trail, string from, string to, CancellationToken cancellationToken = default) =>
        CallAsync<AuditFilterValuesDto>(
            "GetAuditFilters",
            HttpMethod.Get,
            $"api/audit/filters?trail={trail}&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}",
            null,
            cancellationToken);
}
