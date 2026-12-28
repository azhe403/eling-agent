using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eling.Backend.Shell;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The one entry point for running a command line: in the foreground it waits
/// and returns the captured result, with <c>background = true</c> it starts a
/// detached job and returns its id and pid.
/// </summary>
/// <remarks>
/// Both modes delegate to the same implementations the old separate tools
/// used (<see cref="ShellTools"/> and <see cref="ShellJobTools"/>), so the
/// security gates, the timeout handling and the job registry stay exactly as
/// they were. <c>shell_execute</c> and <c>shell_job_start</c> remain registered
/// as deprecated aliases for prompts and skills that still name them.
/// Foreground-only arguments (timeout, output cap) are ignored in background
/// mode, and the job-only ones (tag) are ignored in the foreground.
/// </remarks>
[McpServerToolType]
public sealed class ShellTool
{
    private readonly ShellTools _shellForeground;
    private readonly ShellJobTools _shellBackground;

    public ShellTool(
        ShellConfigStore store,
        ILogger<ShellTools>? foregroundLogger,
        ILogger<ShellJobTools>? backgroundLogger,
        ShellSessionRoot sessionRoot,
        ShellGuard guard,
        ShellJobLauncher launcher,
        ShellJobStore jobStore,
        ShellProcessProbe probe)
    {
        _shellForeground = new ShellTools(store, foregroundLogger, sessionRoot);
        _shellBackground = new ShellJobTools(guard, launcher, jobStore, probe, store, backgroundLogger);
    }

    [McpServerTool(Name = "shell"), Description("Run a shell command line (cmd.exe /c on Windows, /bin/sh -c elsewhere), foreground by default: waits for it and returns exitCode, standardOutput, standardError, truncated, timedOut and durationMs. With background=true it starts a long-running detached job instead and returns jobId and pid, managed with shell_job_list, shell_job_log, shell_job_wait, shell_job_stop and shell_job_set_policy. Pipes and redirection work in both modes, and both share the same security gates. Disabled by default; the user enables it in shell-config.json. Refused with a code before anything runs when: the command is empty (invalid_argument), the tool is disabled (shell_disabled), the command targets a system root or disk volume (guardrail_violation), a user-blocked pattern matches (command_blocked), or the working directory is missing (not_found) or outside the sandbox (sandbox_violation). A non-zero exitCode is a normal result, not an error. Use the dedicated file tools for reading and writing files.")]
    public async Task<string> RunAsync(
        [Description("Command line to run, e.g. 'git status'. Passing the whole line to the shell means pipes and redirection behave as the user expects.")] string command,
        [Description("One sentence on what the command is for.")] string description,
        [Description("true starts a detached job and returns jobId and pid (use it for servers and other long-running commands); false (default) waits for the command and returns its output.")] bool background = false,
        [Description("Directory to run in. A relative path resolves against the launched workspace, not necessarily the filesystem memory-scope root. Absolute paths are used as given. Defaults to '.'.")] string workingDirectory = ".",
        [Description("Foreground only. Kill the entire process tree after this many milliseconds, clamped to [1000, 600000]. Omit to use the default timeout from the user's configuration.")] int? timeoutMs = null,
        [Description("Foreground only. Per-stream output cap in bytes, clamped to [1024, 1048576]. Omit to use the default from the user's configuration.")] int? maxOutputBytes = null,
        [Description("Environment variables for the command, merged over the inherited environment. Names must match [A-Za-z_][A-Za-z0-9_]*; values are never echoed back. In background mode they are kept for a restart.")] IReadOnlyDictionary<string, string>? environment = null,
        [Description("Background only. Optional short label for the job, shown in the Shell Jobs list. At most 64 characters, no control characters.")] string? tag = null,
        [Description("Background only. Optional port to wait for before returning, e.g. 4427. The call blocks until the port accepts a connection (and healthPath answers 2xx, when given) or readyTimeoutMs runs out; on timeout the job keeps running and readiness.ready is false.")] int? readyPort = null,
        [Description("Background only. How long to wait for readyPort, in milliseconds. Default 90000, clamped 1000-600000. Ignored without readyPort.")] int? readyTimeoutMs = null,
        [Description("Background only. Optional HTTP path checked on readyPort, e.g. '/health'. The port only counts as ready when it answers 2xx.")] string? healthPath = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null,
        RequestContext<CallToolRequestParams>? context = null)
    {
        var result = background
            ? await _shellBackground.StartAsync(
                command,
                description,
                workingDirectory,
                environment,
                tag,
                readyPort,
                readyTimeoutMs,
                healthPath,
                cancellationToken)
            : await _shellForeground.ExecuteAsync(
                command,
                description,
                workingDirectory,
                timeoutMs,
                maxOutputBytes,
                environment,
                cancellationToken,
                server,
                context);

        return WithMode(result, background ? "background" : "foreground");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Adds the mode to whichever envelope the delegated tool produced, so one
    /// tool's answer says which shape it is at a glance: a foreground result
    /// (exitCode, standardOutput, standardError) or a background job (jobId,
    /// pid). A refusal keeps its code and gains the mode it was refused for.
    /// </summary>
    private static string WithMode(string json, string mode)
    {
        if (JsonNode.Parse(json) is JsonObject payload)
        {
            payload["mode"] = mode;
            return payload.ToJsonString(JsonOptions);
        }

        return json;
    }
}
