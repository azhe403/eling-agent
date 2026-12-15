using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Owns the one install slot of this process: a dashboard click starts a run in
/// the background and polls its state, while a tool call awaits the same engine
/// directly. Two runs never overlap; the engine's lock file covers the other
/// Eling processes on the machine.
/// </summary>
public sealed class SelfUpdateCoordinator
{
    private readonly SelfUpdateEngine _selfEngine;
    private readonly ILogger<SelfUpdateCoordinator> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _startGate = new();
    private SelfUpdateRunState _selfState;
    private Task<SelfUpdateResult>? _background;

    public SelfUpdateCoordinator(
        SelfUpdateEngine engine,
        ILogger<SelfUpdateCoordinator> logger,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(logger);

        _selfEngine = engine;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _selfState = new SelfUpdateRunState { UpdatedAt = _time.GetUtcNow() };
    }

    /// <summary>The current install state, safe to poll.</summary>
    public SelfUpdateRunState GetState()
    {
        lock (_startGate)
        {
            return _selfState;
        }
    }

    /// <summary>
    /// Starts an install in the background once; returns <c>false</c> when one
    /// is already running (the dashboard then keeps polling the same run).
    /// </summary>
    public bool TryStartInBackground()
    {
        lock (_startGate)
        {
            if (_background is { IsCompleted: false })
            {
                return false;
            }

            SetStateLocked(new SelfUpdateRunState
            {
                Phase = SelfUpdatePhase.Checking,
                Percent = 0,
                Message = "Starting the update…",
                Running = true,
                UpdatedAt = _time.GetUtcNow(),
            });
            _background = Task.Run(() => RunAsync(dryRun: false, progress: new StateProgress(this)));
            return true;
        }
    }

    /// <summary>
    /// Runs an update (or a dry run) to completion. Used by the <c>self_update</c>
    /// tool, which needs the result in its response.
    /// </summary>
    public async Task<SelfUpdateResult> RunAsync(
        bool dryRun,
        IProgress<SelfUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var result = await _selfEngine.ApplyAsync(dryRun, progress, cancellationToken);
            lock (_startGate)
            {
                SetStateLocked(new SelfUpdateRunState
                {
                    Phase = PhaseFor(result.Status),
                    Percent = 100,
                    Message = result.Message,
                    Running = false,
                    Result = result,
                    UpdatedAt = _time.GetUtcNow(),
                });
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Self-update run failed");
            var failed = new SelfUpdateResult
            {
                Status = SelfUpdateStatus.Failed,
                CurrentVersion = _selfEngine.CurrentVersion,
                InstalledVersion = _selfEngine.InstalledVersion,
                InstallDirectory = _selfEngine.InstallDirectory,
                Message = $"The update failed: {ex.Message}",
            };
            lock (_startGate)
            {
                SetStateLocked(new SelfUpdateRunState
                {
                    Phase = SelfUpdatePhase.Failed,
                    Percent = 100,
                    Message = failed.Message,
                    Running = false,
                    Result = failed,
                    UpdatedAt = _time.GetUtcNow(),
                });
            }

            return failed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void UpdateProgress(SelfUpdateProgress progress)
    {
        lock (_startGate)
        {
            SetStateLocked(_selfState with
            {
                Phase = progress.Phase,
                Percent = progress.Percent,
                Message = progress.Message ?? _selfState.Message,
                Running = progress.Phase is not (
                    SelfUpdatePhase.Succeeded
                    or SelfUpdatePhase.Failed
                    or SelfUpdatePhase.UpToDate
                    or SelfUpdatePhase.Unsupported),
                UpdatedAt = _time.GetUtcNow(),
            });
        }
    }

    private void SetStateLocked(SelfUpdateRunState state) => _selfState = state;

    private static string PhaseFor(string status) => status switch
    {
        SelfUpdateStatus.Applied or SelfUpdateStatus.Staged or SelfUpdateStatus.Restarting
            => SelfUpdatePhase.Succeeded,
        SelfUpdateStatus.UpToDate => SelfUpdatePhase.UpToDate,
        SelfUpdateStatus.Unsupported => SelfUpdatePhase.Unsupported,
        SelfUpdateStatus.Failed => SelfUpdatePhase.Failed,
        SelfUpdateStatus.Planned => SelfUpdatePhase.Checking,
        _ => SelfUpdatePhase.Failed,
    };

    private sealed class StateProgress(SelfUpdateCoordinator owner) : IProgress<SelfUpdateProgress>
    {
        public void Report(SelfUpdateProgress value) => owner.UpdateProgress(value);
    }
}
