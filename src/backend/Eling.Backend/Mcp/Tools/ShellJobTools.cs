using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Eling.Backend.Dtos;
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
        [Description("Optional short label for the job, shown in the Shell Jobs list. At most 64 characters, no control characters.")] string? tag = null,
        [Description("Optional port to wait for before returning, e.g. 4427. After the job starts the call blocks until the port accepts a connection (and healthPath answers 2xx, when given) or readyTimeoutMs runs out. On timeout the job keeps running and readiness.ready is false.")] int? readyPort = null,
        [Description("How long to wait for readyPort, in milliseconds. Default 90000, clamped 1000-600000. Ignored without readyPort.")] int? readyTimeoutMs = null,
        [Description("Optional HTTP path checked on readyPort, e.g. '/health'. The port only counts as ready when it answers 2xx.")] string? healthPath = null,
        CancellationToken cancellationToken = default)
    {
        if (readyPort is int invalidPort && (invalidPort < 1 || invalidPort > 65535))
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope("readyPort must be 1-65535.", "invalid_argument"));
        }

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

        return readyPort is { } port
            ? WaitForReadyAsync(record, port, readyTimeoutMs, healthPath, cancellationToken)
            : Task.FromResult(WithOk(record));
    }

    /// <summary>
    /// Blocks the tool call until the started job's port answers, reusing
    /// <see cref="PortWaitTool"/> so the probe, the health path and the timeout
    /// have one implementation. A timeout is a result, never a reason to stop
    /// the job: it keeps running and the answer says ready=false.
    /// </summary>
    private async Task<string> WaitForReadyAsync(
        ShellJobRecord record,
        int port,
        int? readyTimeoutMs,
        string? healthPath,
        CancellationToken cancellationToken)
    {
        var timeoutMs = Math.Clamp(readyTimeoutMs ?? 90_000, 1_000, 600_000);
        var wait = await new PortWaitTool().WaitAsync([port], "all", timeoutMs, healthPath, cancellationToken);

        if (!wait.Satisfied)
        {
            _shellLogger?.LogWarning(
                "Shell job {JobId} did not open port {Port} within {TimeoutMs} ms; it keeps running",
                record.Id, port, timeoutMs);
        }

        var entry = wait.Ports.FirstOrDefault();
        var readiness = new
        {
            ready = wait.Satisfied,
            waitedMs = wait.ElapsedMs,
            port,
            healthPath,
            error = wait.Satisfied ? null : entry?.LastError
        };
        return WithOk(record, readiness);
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

    [McpServerTool(Name = "shell_job_set_policy"), Description("Change a shell job's restart policy without restarting it. policy is one of: Off (never started or restarted automatically), Always (started when Eling starts and restarted after every exit, even after a manual stop), UnlessStopped (like Always, but a job stopped by hand stays stopped, also across an Eling restart), OnFailure (restarted only after a non-zero or unknown exit, and not started when Eling starts). Names are exact and case-insensitive; numbers are rejected. Any policy other than Off is refused before the change with the same codes as shell_job_start: shell_disabled, guardrail_violation, command_blocked, not_found (missing directory or unknown job) or sandbox_violation. Off is always accepted.")]
    public Task<string> SetPolicyAsync(
        [Description("Job id returned by shell (background=true) or the deprecated shell_job_start.")] string jobId,
        [Description("Restart policy: Off, Always, UnlessStopped or OnFailure.")] string policy)
    {
        var parsed = ShellJobRestartPolicyChange.Parse(policy);
        if (parsed is null)
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope(
                $"policy must be one of {ShellJobRestartPolicyChange.Names}.", "invalid_argument"));
        }

        ShellJobRecord? record;
        try
        {
            record = _shellStore.Get(jobId);
        }
        catch (IOException ex)
        {
            _shellLogger?.LogWarning(ex, "shell_job_set_policy could not read the registry for {JobId}", jobId);
            return Task.FromResult(BusyEnvelope());
        }

        if (record is null)
        {
            return Task.FromResult(ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found"));
        }

        // Off starts nothing, so only a policy that can launch the command is gated.
        if (parsed != ShellJobRestartPolicy.Off)
        {
            var validation = _shellGuard.Validate(record.Command, record.WorkingDirectory);
            if (!validation.Ok)
            {
                return Task.FromResult(ShellGuard.ErrorEnvelope(validation.Error, validation.Code));
            }
        }

        ShellJobRecord updated;
        try
        {
            updated = ShellJobRestartPolicyChange.Apply(_shellStore, jobId, parsed.Value);
        }
        catch (KeyNotFoundException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_set_policy asked for an unknown job {JobId}", jobId);
            return Task.FromResult(ShellGuard.ErrorEnvelope($"Unknown job {jobId}.", "not_found"));
        }
        catch (IOException ex)
        {
            _shellLogger?.LogWarning(ex, "shell_job_set_policy could not write the registry for {JobId}", jobId);
            return Task.FromResult(BusyEnvelope());
        }

        _shellLogger?.LogInformation(
            "shell_job_set_policy {JobId}: restart policy is now {Policy}", jobId, updated.RestartPolicy);

        return Task.FromResult(JsonSerializer.Serialize(new
        {
            ok = true,
            jobId,
            status = updated.Status.ToString(),
            restartPolicy = updated.RestartPolicy.ToString()
        }, JsonOptions));
    }

    private static string BusyEnvelope()
        => ShellGuard.ErrorEnvelope(
            "The shell job registry is busy; another Eling process is writing it. Try again.", "busy");

    /// <summary>
    /// The chat-facing job shape is deliberately narrower than the stored
    /// record: callers get a jobId, a readable status and the log path, never
    /// internal file names.
    /// </summary>
    private static string WithOk(ShellJobRecord record, object? readiness = null)
    {
        var json = JsonSerializer.Serialize(new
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

        // Only a ready-wait adds the field: a start without readyPort keeps
        // exactly the answer it had before.
        if (readiness is null)
        {
            return json;
        }

        if (JsonNode.Parse(json) is JsonObject node)
        {
            node["readiness"] = JsonSerializer.SerializeToNode(readiness, JsonOptions);
            return node.ToJsonString(JsonOptions);
        }

        return json;
    }
}
