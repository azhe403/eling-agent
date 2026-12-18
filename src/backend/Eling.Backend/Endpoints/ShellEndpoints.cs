using Eling.Backend.Bootstrap;
using Eling.Backend.Dtos;
using Eling.Backend.Shell;
using Eling.Core.Database;
using Eling.Core.Shell;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Endpoints;

/// <summary>
/// Dashboard read/write access to the global <c>shell_execute</c> configuration.
/// The PUT is a full replacement: the body is the complete configuration, not a
/// patch. Rules whose path/pattern is blank are dropped by the store, and a
/// rule whose <c>Enabled</c> changed is stamped with the change time so the UI
/// can show when it was last touched.
/// </summary>
public static class ShellEndpoints
{
    public static WebApplication MapShellEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/shell");

        group.MapGet("/config", (ShellConfigStore store) => TypedResults.Ok(store.GetConfig()));

        group.MapPut("/config", (ShellConfigStore store, ShellConfig req, ILogger<ShellConfigStore> logger) =>
        {
            if (req.DefaultTimeoutSeconds < 1)
            {
                return Results.BadRequest("defaultTimeoutSeconds must be at least 1.");
            }

            if (req.MaxOutputBytes < 1)
            {
                return Results.BadRequest("maxOutputBytes must be at least 1.");
            }

            // The store's Update re-reads the file under its gate and pins the
            // top-level UpdatedAt itself, so the delta is computed against the
            // snapshot it hands us instead of a second GetConfig read.
            try
            {
                var persisted = store.Update(current => PackWithStamp(current, req));
                return TypedResults.Ok(persisted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "PUT /api/shell/config could not persist to {FileName}", "shell-config.json");
                return Results.Problem(statusCode: 500, title: "Could not save the shell configuration.", detail: ex.Message);
            }
        });

        // Long-running jobs: read/tail/stop/forget only. A create route would
        // expose a second RCE-equivalent surface over HTTP, so starting stays
        // in the MCP tool.
        // docs/sorting-standard.md: the server orders the list, and an unknown
        // sort or order falls back to the default instead of answering 400.
        group.MapGet("/jobs", (ShellJobStore store, string? sort, string? order) =>
        {
            ShellJobSort.TryParseKey(sort, out var key);
            DatabaseConnectionSort.TryParseOrder(order, out var direction);
            return TypedResults.Ok(ShellJobSort.Apply(store.List(), key, direction));
        });

        group.MapGet("/jobs/{id}", (string id, ShellJobStore store) =>
        {
            try
            {
                var record = store.Get(id);
                return record is null ? Results.NotFound() : Results.Ok(record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Problem(ex);
            }
        });

        group.MapGet("/jobs/{id}/log", (string id, int? tail, int? maxBytes, ShellJobStore store) =>
        {
            if (tail is < 1 or > 2_000)
            {
                return Results.BadRequest("tail must be between 1 and 2000.");
            }

            if (maxBytes is < 1_024 or > 1_048_576)
            {
                return Results.BadRequest("maxBytes must be between 1024 and 1048576.");
            }

            try
            {
                return Results.Ok(store.ReadTail(id, tail ?? 200, maxBytes ?? 65_536));
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Problem(ex);
            }
        });

        // Live log: server-sent events, so a line appears as soon as the job
        // writes it. The unknown-job and bad-argument answers come before the
        // stream starts, so they are ordinary status codes, not a broken stream.
        group.MapGet("/jobs/{id}/stream", async (HttpContext context, string id, int? tail, ShellJobStore store, ILogger<ShellJobStore> logger) =>
        {
            if (tail is < 1 or > 2_000)
            {
                await Results.BadRequest("tail must be between 1 and 2000.").ExecuteAsync(context);
                return;
            }

            try
            {
                if (store.Get(id) is null)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Problem(ex).ExecuteAsync(context);
                return;
            }

            await ShellJobLogStream.WriteAsync(context, store, id, tail ?? 200, logger, context.RequestAborted);
        }).ExcludeFromDescription();

        // Rerun a known job with its stored command + working directory. A running
        // job is stopped first (identity-checked, whole tree), so Restart never
        // needs a separate Stop. Re-runs all five ShellGuard gates; no arbitrary
        // command, no create route, and a new ShellJobRecord is created while the
        // old one is marked Stopped.
        group.MapPost("/jobs/{id}/restart", (string id, HttpContext context, ShellJobStore store, ShellGuard guard, ShellJobLauncher launcher, ShellProcessProbe probe) =>
        {
            try
            {
                var current = store.Get(id);
                if (current is null)
                {
                    return Results.NotFound();
                }

                if (current.Status == ShellJobStatus.Running)
                {
                    if (probe.Check(current.Pid, current.ProcessStartTicks) != ShellProcessState.Live)
                    {
                        return Results.Conflict($"Job {id} is no longer running under its recorded pid.");
                    }

                    // The job object kills every descendant in one call; the
                    // tree walk is the fallback for a job launched by an older
                    // backend generation, whose handle died with that process.
                    if (!ShellJobObjects.TryTerminate(id))
                    {
                        probe.KillTree(current.Pid);
                    }

                    WaitForExit(probe, current.Pid, current.ProcessStartTicks);
                    // Unconditional like the stop route: the store reconciles the
                    // killed pid to Lost before this body runs, and the stop was ours.
                    store.Update(id, record => record with
                    {
                        Status = ShellJobStatus.Stopped,
                        FinishedAt = record.FinishedAt ?? DateTimeOffset.UtcNow,
                        StopReason = "restarted"
                    });

                    // Re-read after the stop so the rerun uses the reconciled record.
                    current = store.Get(id);
                    if (current is null)
                    {
                        return Results.NotFound();
                    }
                }

                // A job from another workspace was accepted when it was created; this
                // process's root is not a reason to refuse it now. Policy still applies.
                var validation = guard.Validate(current.Command, current.WorkingDirectory, enforceDirectoryBoundary: false);
                if (!validation.Ok)
                {
                    return Refusal(validation, context);
                }

                var launched = launcher.Start(
                    current.Command,
                    validation.Directory ?? current.WorkingDirectory,
                    store.ReadEnvironment(id),
                    current.Tag,
                    restartPolicy: current.RestartPolicy);
                if (launched.Status == ShellJobStatus.Lost)
                {
                    context.Items[ApiEnvelopeMiddleware.ErrorCodeItem] = "internal_error";
                    return Results.Json(
                        new { ok = false, message = "Could not launch the background job.", code = "internal_error" },
                        statusCode: StatusCodes.Status500InternalServerError);
                }

                return Results.Ok(launched);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Problem(ex);
            }
        });

        group.MapPost("/jobs/{id}/stop", (string id, ShellJobStore store, ShellProcessProbe probe) =>
        {
            try
            {
                var record = store.Get(id)
                    ?? throw new KeyNotFoundException($"Unknown job {id}.");
                if (record.Status != ShellJobStatus.Running)
                {
                    return Results.Conflict($"Job {id} is already {record.Status}.");
                }

                if (probe.Check(record.Pid, record.ProcessStartTicks) != ShellProcessState.Live)
                {
                    return Results.Conflict($"Job {id} is no longer running under its recorded pid.");
                }

                // Re-verify after the first identity check to narrow the
                // kill-after-recycle window; see spec §3.7 for the residual.
                var current = store.Get(id);
                if (current is null
                    || current.Status != ShellJobStatus.Running
                    || probe.Check(current.Pid, current.ProcessStartTicks) != ShellProcessState.Live)
                {
                    return Results.Conflict($"Job {id} is no longer running under its recorded pid.");
                }

                if (!ShellJobObjects.TryTerminate(id))
                {
                    probe.KillTree(record.Pid);
                }

                var stopped = store.Update(id, current => current with
                {
                    Status = ShellJobStatus.Stopped,
                    FinishedAt = DateTimeOffset.UtcNow,
                    StopReason = "stopped-by-user"
                });
                return Results.Ok(stopped);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Problem(ex);
            }
        });

        group.MapPut("jobs/{id}/policy", (string id, ShellJobPolicyRequest request, ShellJobStore store) =>
        {
            var policy = ParsePolicy(request.Policy);
            if (policy is null)
            {
                return Results.BadRequest(
                    $"policy must be one of {string.Join(", ", Enum.GetNames<ShellJobRestartPolicy>())}.");
            }

            try
            {
                // Every status is allowed: the supervisor reads the policy on its
                // next tick, so a running job picks it up without a restart.
                return Results.Ok(store.Update(id, record => record with { RestartPolicy = policy.Value }));
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Problem(ex);
            }
        });

        group.MapDelete("/jobs/{id}", (string id, ShellJobStore store) =>
        {
            try
            {
                store.Forget(id);
                return Results.NoContent();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Problem(ex);
            }
        });

        return app;
    }

    private static IResult Problem(Exception ex)
        => Results.Problem(statusCode: 500, title: "Shell job store operation failed.", detail: ex.Message);

    /// <summary>
    /// Exact policy name, case-insensitive. Numeric or combined values are
    /// rejected: the enum is a closed set of names, not a bit field.
    /// </summary>
    private static ShellJobRestartPolicy? ParsePolicy(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        foreach (var policy in Enum.GetValues<ShellJobRestartPolicy>())
        {
            if (string.Equals(policy.ToString(), name, StringComparison.OrdinalIgnoreCase))
            {
                return policy;
            }
        }

        return null;
    }

    /// <summary>
    /// Bounded wait after the kill, so a restarted job does not race the tree it
    /// just terminated for the same port. A pid that outlives the window is left
    /// to reconciliation instead of blocking the request forever.
    /// </summary>
    private static void WaitForExit(ShellProcessProbe probe, int pid, long startTicks)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (probe.Check(pid, startTicks) != ShellProcessState.Live)
            {
                return;
            }

            Thread.Sleep(100);
        }
    }

    /// <summary>
    /// ShellGuard refusal for restart: policy and invalid-input failures. The
    /// `ApiEnvelopeMiddleware` emits `{ code, message, data }` for non-2xx.
    /// </summary>
    private static IResult Refusal(ShellGuardResult validation, HttpContext context)
    {
        var status = validation.Code switch
        {
            "shell_disabled" => StatusCodes.Status503ServiceUnavailable,
            "invalid_argument" or "not_found" or "sandbox_violation" => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict, // guardrail_violation, command_blocked
        };

        // ApiEnvelopeMiddleware rewrites non-2xx to { code, message, data }; the
        // domain code travels via the error-code item, the text via `message`.
        context.Items[ApiEnvelopeMiddleware.ErrorCodeItem] = validation.Code;
        return Results.Json(new { message = validation.Error }, statusCode: status);
    }

    private static ShellConfig PackWithStamp(ShellConfig current, ShellConfig req)
    {
        var now = DateTimeOffset.UtcNow;

        return new ShellConfig(
            enabled: req.Enabled,
            restrictToAllowedDirectories: req.RestrictToAllowedDirectories,
            allowedDirectories: (req.AllowedDirectories ?? [])
                .Where(rule => rule is not null)
                .Select(rule =>
                {
                    var path = rule.Path?.Trim() ?? "";
                    return new AllowedDirectoryRule(
                        path: path,
                        enabled: rule.Enabled,
                        createdAt: rule.CreatedAt,
                        updatedAt: ChangedStamp(current.AllowedDirectories, existing => existing.Path, path, rule.Enabled, rule.UpdatedAt, now));
                })
                .ToList(),
            blockedCommands: (req.BlockedCommands ?? [])
                .Where(rule => rule is not null)
                .Select(rule =>
                {
                    var pattern = rule.Pattern?.Trim() ?? "";
                    return new BlockedCommandRule(
                        pattern: pattern,
                        enabled: rule.Enabled,
                        createdAt: rule.CreatedAt,
                        updatedAt: ChangedStamp(current.BlockedCommands, existing => existing.Pattern, pattern, rule.Enabled, rule.UpdatedAt, now));
                })
                .ToList(),
            rootGuardrail: req.RootGuardrail,
            defaultTimeoutSeconds: req.DefaultTimeoutSeconds,
            maxOutputBytes: req.MaxOutputBytes);
    }

    /// <summary>
    /// The rule's <c>UpdatedAt</c>: the change time when this rule existed
    /// before with the opposite <c>Enabled</c>, otherwise whatever the client
    /// sent. Matching is by path/pattern, case-insensitively — never by list
    /// position, because the body may add, drop or reorder rules.
    /// </summary>
    private static DateTimeOffset? ChangedStamp<T>(
        List<T> existing,
        Func<T, string> key,
        string value,
        bool enabled,
        DateTimeOffset? provided,
        DateTimeOffset now)
        where T : ShellRuleBase
    {
        var previous = existing.FirstOrDefault(rule => string.Equals(key(rule), value, StringComparison.OrdinalIgnoreCase));
        return previous is not null && previous.Enabled != enabled ? now : provided;
    }
}
