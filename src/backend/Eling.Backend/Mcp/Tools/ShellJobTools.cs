using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Shell;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// Chat-facing control for long-running shell jobs. Starting is the only
/// capability that launches a process; the other three tools are read/stop.
/// </summary>
[McpServerToolType]
public sealed class ShellJobTools
{
    private const int MaxTagLength = 64;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ShellGuard _shellGuard;
    private readonly ShellJobLauncher _shellLauncher;
    private readonly ShellJobStore _shellStore;
    private readonly ShellProcessProbe _shellProbe;
    private readonly ShellConfigStore _shellConfig;
    private readonly ILogger<ShellJobTools>? _shellLogger;

    public ShellJobTools(
        ShellGuard guard,
        ShellJobLauncher launcher,
        ShellJobStore store,
        ShellProcessProbe probe,
        ShellConfigStore config,
        ILogger<ShellJobTools>? logger)
    {
        _shellGuard = guard;
        _shellLauncher = launcher;
        _shellStore = store;
        _shellProbe = probe;
        _shellConfig = config;
        _shellLogger = logger;
    }

    [McpServerTool(Name = "shell_job_start"), Description("Deprecated alias of `shell` with background=true. Start a long-running detached shell job and return its jobId and pid. The same security gates as `shell` apply. environment is merged over the inherited environment and kept for a restart. Use shell_job_log to read its output and shell_job_stop to terminate it. Disabled by default with `shell`.")]
    public Task<string> StartAsync(
        [Description("Command line to run, with pipes and redirection supported.")] string command,
        [Description("One sentence on what the job is for.")] string description,
        [Description("Directory to run in, relative to the launched workspace or absolute. Defaults to '.'.")] string workingDirectory = ".",
        [Description("Environment variables for the job, merged over the inherited environment. Names must match [A-Za-z_][A-Za-z0-9_]*; values are never echoed back. Kept for a restart.")] IReadOnlyDictionary<string, string>? environment = null,
        [Description("Optional short label for the job, shown in the Shell Jobs list. At most 64 characters, no control characters.")] string? tag = null)
    {
        var validation = _shellGuard.Validate(command, workingDirectory);
        if (!validation.Ok)
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope(validation.Error, validation.Code));
        }

        var environmentCheck = ShellEnvironment.Validate(environment);
        if (!environmentCheck.Ok)
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope(environmentCheck.Error, "invalid_argument"));
        }

        var normalizedTag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        if (normalizedTag is { Length: > MaxTagLength } || normalizedTag?.Any(char.IsControl) == true)
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope(
                $"tag must be at most {MaxTagLength} characters with no control characters.", "invalid_argument"));
        }

        var record = _shellLauncher.Start(command, validation.Directory, environmentCheck.Variables, normalizedTag);
        if (record.Status == ShellJobStatus.Lost)
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope("Could not launch the background job.", "internal_error"));
        }

        _shellLogger?.LogInformation(
            "shell_job_start {Description}: {Command} in {Directory} (job {JobId}, pid {Pid})",
            description, command, validation.Directory, record.Id, record.Pid);

        return Task.FromResult(WithOk(record));
    }

    [McpServerTool(Name = "shell_job_list"), Description("List all shell jobs, newest first, with status, pid, started time and exit code when known.")]
    public Task<string> ListAsync()
        => Task.FromResult(JsonSerializer.Serialize(new { jobs = _shellStore.List() }, JsonOptions));

    [McpServerTool(Name = "shell_job_log"), Description("Read a shell job's log. With no options it returns the last lines. contains searches the whole log (case-insensitive text, not regex) and returns the last matches. sinceOffset reads forward from a byte position and returns the first lines after it: pass the nextOffset of an earlier result to get only new output, and repeat while truncated is true. The two can be combined. While the job runs, an unfinished last line is held back from searches and offset reads. tail is the maximum number of lines, default 200 (clamped to 1-2000); maxBytes defaults to the configured output cap (clamped to 1024-1048576).")]
    public Task<string> LogAsync(
        [Description("Job id returned by shell (background=true) or the deprecated shell_job_start.")] string jobId,
        [Description("Maximum number of lines to return.")] int? tail = null,
        [Description("Maximum bytes to return across those lines.")] int? maxBytes = null,
        [Description("Only return lines containing this text.")] string? contains = null,
        [Description("Byte offset from an earlier nextOffset; 0 reads from the start.")] long? sinceOffset = null)
    {
        try
        {
            var effectiveMaxBytes = maxBytes ?? _shellConfig.GetConfig().MaxOutputBytes;
            return Task.FromResult(JsonSerializer.Serialize(
                _shellStore.ReadTail(jobId, tail ?? 200, effectiveMaxBytes, contains, sinceOffset), JsonOptions));
        }
        catch (KeyNotFoundException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_log asked for an unknown job {JobId}", jobId);
            return Task.FromResult(ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found"));
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_log got a bad offset for job {JobId}", jobId);
            return Task.FromResult(ShellGuard.ErrorEnvelope(ex.Message, "invalid_argument"));
        }
        catch (IOException ex)
        {
            _shellLogger?.LogWarning(ex, "shell_job_log could not read the registry for {JobId}", jobId);
            return Task.FromResult(BusyEnvelope());
        }
    }

    [McpServerTool(Name = "shell_job_wait"), Description("Wait for a shell job to finish, like commit_wait: it blocks until the job leaves Running or timeoutMs runs out, then returns the final status, exit code and log tail. A timeout is reported as timedOut=true and leaves the job running. The registry is polled, so a dead process is reconciled from its exit file. tail is the maximum number of lines, default 200 (clamped to 1-2000).")]
    public async Task<string> WaitAsync(
        [Description("Job id returned by shell (background=true) or the deprecated shell_job_start.")] string jobId,
        [Description("How long to wait in milliseconds, clamped to [1000, 600000]. Omit to use the configured shell timeout.")] int? timeoutMs = null,
        [Description("Maximum number of log lines to return.")] int? tail = null,
        CancellationToken cancellationToken = default)
    {
        var configured = (int)Math.Clamp((long)_shellConfig.GetConfig().DefaultTimeoutSeconds * 1_000, 1_000, 600_000);
        var limit = Math.Clamp(timeoutMs ?? configured, 1_000, 600_000);
        var started = DateTimeOffset.UtcNow;

        ShellJobRecord? record;
        try
        {
            record = _shellStore.Get(jobId) ?? throw new KeyNotFoundException($"Unknown job {jobId}.");
        }
        catch (KeyNotFoundException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_wait asked for an unknown job {JobId}", jobId);
            return ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found");
        }
        catch (IOException ex)
        {
            _shellLogger?.LogWarning(ex, "shell_job_wait could not read the registry for {JobId}", jobId);
            return BusyEnvelope();
        }

        var interval = 250;
        while (record.Status == ShellJobStatus.Running
            && (DateTimeOffset.UtcNow - started).TotalMilliseconds < limit)
        {
            await Task.Delay(interval, cancellationToken);
            interval = Math.Min(interval * 2, 2_000);
            try
            {
                record = _shellStore.Get(jobId) ?? throw new KeyNotFoundException($"Unknown job {jobId}.");
            }
            catch (KeyNotFoundException ex)
            {
                _shellLogger?.LogDebug(ex, "shell_job_wait lost job {JobId} while waiting", jobId);
                return ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found");
            }
            catch (IOException ex)
            {
                _shellLogger?.LogWarning(ex, "shell_job_wait could not read the registry for {JobId}", jobId);
                return BusyEnvelope();
            }
        }

        ShellJobLogTail log;
        try
        {
            log = _shellStore.ReadTail(jobId, tail ?? 200, _shellConfig.GetConfig().MaxOutputBytes);
        }
        catch (KeyNotFoundException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_wait lost job {JobId} before reading its log", jobId);
            return ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found");
        }
        catch (IOException ex)
        {
            _shellLogger?.LogWarning(ex, "shell_job_wait could not read the log of {JobId}", jobId);
            return BusyEnvelope();
        }

        var timedOut = record.Status == ShellJobStatus.Running;
        var waitedMs = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds;
        _shellLogger?.LogInformation(
            "shell_job_wait {JobId}: {Status} after {WaitedMs} ms (timedOut: {TimedOut})",
            jobId, record.Status, waitedMs, timedOut);

        return JsonSerializer.Serialize(new
        {
            jobId,
            status = record.Status.ToString(),
            exitCode = record.ExitCode,
            startedAt = record.StartedAt,
            finishedAt = record.FinishedAt,
            durationMs = (long)((record.FinishedAt ?? DateTimeOffset.UtcNow) - record.StartedAt).TotalMilliseconds,
            waitedMs,
            timedOut,
            lines = log.Lines,
            truncated = log.Truncated,
            nextOffset = log.NextOffset
        }, JsonOptions);
    }

    [McpServerTool(Name = "shell_job_stop"), Description("Stop a running shell job by terminating its whole process tree. Returns the updated job record with status Stopped.")]
    public Task<string> StopAsync([Description("Job id returned by shell (background=true) or the deprecated shell_job_start.")] string jobId)
    {
        try
        {
            var record = _shellStore.Get(jobId)
                ?? throw new KeyNotFoundException($"Unknown job {jobId}.");

            if (record.Status != ShellJobStatus.Running)
            {
                return Task.FromResult(ShellGuard.ErrorEnvelope(
                    $"Job {jobId} is already {record.Status}.", "invalid_state"));
            }

            var identity = _shellProbe.Check(record.Pid, record.ProcessStartTicks);
            if (identity != ShellProcessState.Live)
            {
                // A gone or recycled pid must never be signalled. Reconcile the
                // record through the store's own logic by leaving its status
                // alone until the next read, then return the resolved value.
                var resolved = _shellStore.Get(jobId)!;
                return Task.FromResult(WithOk(resolved));
            }

            // Re-read under the store lock immediately before signalling: the
            // first identity check may have been seconds ago while the log was
            // fetched. A narrow TOCTOU window remains and is documented in §3.7.
            var current = _shellStore.Get(jobId);
            if (current is null
                || current.Status != ShellJobStatus.Running
                || _shellProbe.Check(current.Pid, current.ProcessStartTicks) != ShellProcessState.Live)
            {
                return Task.FromResult(ShellGuard.ErrorEnvelope($"Job {jobId} is no longer running under its recorded pid.", "invalid_state"));
            }

            if (!ShellJobObjects.TryTerminate(jobId))
            {
                _shellProbe.KillTree(record.Pid);
            }

            var stopped = _shellStore.Update(jobId, current => current with
            {
                Status = ShellJobStatus.Stopped,
                FinishedAt = DateTimeOffset.UtcNow,
                StopReason = "stopped-by-user"
            });
            return Task.FromResult(WithOk(stopped));
        }
        catch (KeyNotFoundException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_stop asked for an unknown job {JobId}", jobId);
            return Task.FromResult(ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found"));
        }
    }

    private static string BusyEnvelope()
        => ShellGuard.ErrorEnvelope(
            "The shell job registry is busy; another Eling process is writing it. Try again.", "busy");

    /// <summary>
    /// The chat-facing job shape is deliberately narrower than the stored
    /// record: callers get a jobId, a readable status and the log path, never
    /// internal file names.
    /// </summary>
    private static string WithOk(ShellJobRecord record)
        => JsonSerializer.Serialize(new
        {
            ok = true,
            jobId = record.Id,
            pid = record.Pid,
            status = record.Status.ToString(),
            logPath = record.LogPath,
            startedAt = record.StartedAt,
            finishedAt = record.FinishedAt,
            exitCode = record.ExitCode,
            stopReason = record.StopReason,
            tag = record.Tag
        }, JsonOptions);
}
