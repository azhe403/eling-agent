using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The data backup and the update of Eling.</summary>
public sealed partial class ElingApiClient
{
    public Task<ApiResult<DataBackupStatusDto>> GetDataBackupStatusAsync(CancellationToken cancellationToken = default) =>
        CallAsync<DataBackupStatusDto>("GetDataBackupStatus", HttpMethod.Get, "api/data-backup/status", null, cancellationToken);

    /// <summary>A null token keeps the stored one. The body is never logged.</summary>
    public Task<ApiResult<object>> SaveDataBackupConfigAsync(string remoteUrl, string? token, bool enabled, int debounceSeconds, CancellationToken cancellationToken = default) =>
        CallAsync<object>("SaveDataBackupConfig", HttpMethod.Put, "api/data-backup/config", new { remoteUrl, token, enabled, debounceSeconds }, cancellationToken);

    public Task<ApiResult<DataBackupSyncDto>> RunDataBackupAsync(bool confirmDeletions, CancellationToken cancellationToken = default) =>
        CallAsync<DataBackupSyncDto>("RunDataBackup", HttpMethod.Post, "api/data-backup/backup", new { confirmDeletions }, cancellationToken);

    public Task<ApiResult<DataBackupRestoreDto>> RestoreDataBackupAsync(bool prune, CancellationToken cancellationToken = default) =>
        CallAsync<DataBackupRestoreDto>("RestoreDataBackup", HttpMethod.Post, "api/data-backup/restore", new { prune, confirmPrune = prune }, cancellationToken);

    public Task<ApiResult<List<BackupCommitDto>>> GetDataBackupLogAsync(CancellationToken cancellationToken = default) =>
        CallAsync<List<BackupCommitDto>>("GetDataBackupLog", HttpMethod.Get, "api/data-backup/log?limit=30", null, cancellationToken);

    public Task<ApiResult<UpdateStatusDto>> GetUpdateStatusAsync(CancellationToken cancellationToken = default) =>
        CallAsync<UpdateStatusDto>("GetUpdateStatus", HttpMethod.Get, "api/update/status", null, cancellationToken);

    public Task<ApiResult<UpdateStatusDto>> CheckForUpdateAsync(CancellationToken cancellationToken = default) =>
        CallAsync<UpdateStatusDto>("CheckForUpdate", HttpMethod.Post, "api/update/check", new { }, cancellationToken);

    /// <summary>Conflict means an install is already running.</summary>
    public Task<ApiResult<UpdateInstallDto>> StartUpdateInstallAsync(CancellationToken cancellationToken = default) =>
        CallAsync<UpdateInstallDto>("StartUpdateInstall", HttpMethod.Post, "api/update/install", new { }, cancellationToken);

    public Task<ApiResult<UpdateInstallDto>> GetUpdateInstallAsync(CancellationToken cancellationToken = default) =>
        CallAsync<UpdateInstallDto>("GetUpdateInstall", HttpMethod.Get, "api/update/install-status", null, cancellationToken);
}
