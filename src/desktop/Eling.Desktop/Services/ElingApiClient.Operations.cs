using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The shell configuration and the commit leases.</summary>
public sealed partial class ElingApiClient
{
    public Task<ApiResult<ShellConfigDto>> GetShellConfigAsync(CancellationToken cancellationToken = default) =>
        CallAsync<ShellConfigDto>("GetShellConfig", HttpMethod.Get, "api/shell/config", null, cancellationToken);

    /// <summary>Replaces the whole configuration.</summary>
    public Task<ApiResult<ShellConfigDto>> SaveShellConfigAsync(ShellConfigDto config, CancellationToken cancellationToken = default) =>
        CallAsync<ShellConfigDto>("SaveShellConfig", HttpMethod.Put, "api/shell/config", config, cancellationToken);

    /// <summary>The leases of every checkout on the backend's machine.</summary>
    public Task<ApiResult<CommitLeaseSnapshotDto>> GetCommitLeasesAsync(CancellationToken cancellationToken = default) =>
        CallAsync<CommitLeaseSnapshotDto>("GetCommitLeases", HttpMethod.Get, "api/commit-lease/active?scope=all", null, cancellationToken);

    /// <summary>Takes a lease away from the session that holds it. Not found means it is already gone.</summary>
    public Task<ApiResult<CommitLeaseSnapshotDto>> ReleaseCommitLeaseAsync(string leaseId, string checkout, CancellationToken cancellationToken = default) =>
        CallAsync<CommitLeaseSnapshotDto>(
            "ReleaseCommitLease",
            HttpMethod.Post,
            $"api/commit-lease/{Uri.EscapeDataString(leaseId)}/release?checkout={Uri.EscapeDataString(checkout)}",
            null,
            cancellationToken);
}
