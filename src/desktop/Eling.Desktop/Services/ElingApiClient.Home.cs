using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The reads of the home page. Each keeps the reason it failed, for its own card.</summary>
public sealed partial class ElingApiClient
{
    public Task<ApiResult<T>> GetHomeAsync<T>(string url, CancellationToken cancellationToken = default) =>
        CallAsync<T>("GetHome", HttpMethod.Get, url, null, cancellationToken);

    /// <summary>The newest changes of the last 24 hours.</summary>
    public Task<ApiResult<AuditEventListDto>> GetRecentChangesAsync(int limit, CancellationToken cancellationToken = default)
    {
        var to = DateTimeOffset.UtcNow;
        var from = Uri.EscapeDataString(to.AddHours(-24).ToString("O", CultureInfo.InvariantCulture));
        var until = Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture));
        return GetHomeAsync<AuditEventListDto>($"api/audit/changes?from={from}&to={until}&limit={limit}", cancellationToken);
    }
}
