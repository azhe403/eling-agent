namespace Eling.Backend.Backup;

/// <summary>
/// Debounced automatic backup: polls the backed-up data's change token and,
/// once the workspace has been quiet for the configured debounce window, runs
/// one sync. A change that keeps coming pushes the window back, so a burst of
/// edits becomes one commit instead of many.
/// </summary>
/// <remarks>
/// Registered in the dashboard owner only. It shares the service's semaphore
/// with the manual buttons, so a run started by a person is never overlapped.
/// </remarks>
public sealed class DataBackupAutoSyncService : IHostedService, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    private readonly DataBackupService _dataService;
    private readonly DataBackupSettingsStore _dataSettings;
    private readonly ILogger<DataBackupAutoSyncService> _logger;

    private CancellationTokenSource? _cts;
    private Task? _loop;

    public DataBackupAutoSyncService(
        DataBackupService service,
        DataBackupSettingsStore settings,
        ILogger<DataBackupAutoSyncService> logger)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _dataService = service;
        _dataSettings = settings;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cts is null)
        {
            return;
        }

        await _cts.CancelAsync();
        if (_loop is not null)
        {
            try
            {
                await _loop.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Data backup auto-sync stopped before its loop finished.");
            }
        }
    }

    public void Dispose()
    {
        _cts?.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var lastToken = _dataService.ChangeToken();
        DateTimeOffset? pendingSince = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PollInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Data backup auto-sync loop cancelled.");
                break;
            }

            var settings = _dataSettings.Get();
            if (!settings.Enabled || !settings.IsConfigured)
            {
                pendingSince = null;
                lastToken = _dataService.ChangeToken();
                continue;
            }

            var token = _dataService.ChangeToken();
            if (!string.Equals(token, lastToken, StringComparison.Ordinal))
            {
                lastToken = token;
                pendingSince = DateTimeOffset.UtcNow;
                continue;
            }

            if (pendingSince is null
                || (DateTimeOffset.UtcNow - pendingSince.Value).TotalSeconds < settings.DebounceSeconds)
            {
                continue;
            }

            pendingSince = null;
            try
            {
                var report = await _dataService.SyncNowAsync(confirmDeletions: false, cancellationToken);
                if (!report.Ok)
                {
                    _logger.LogWarning("Automatic data backup did not complete: {Error}", report.Error);
                }
            }
            catch (Exception ex)
            {
                // The loop must survive any one failed run: the next change
                // starts a fresh attempt.
                _logger.LogError(ex, "Automatic data backup failed.");
            }
        }
    }
}
