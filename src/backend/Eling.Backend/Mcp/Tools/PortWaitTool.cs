using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Bootstrap;
using Eling.Backend.Dtos;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// Waits for local TCP ports to accept connections, bounded by a timeout.
/// Read-only: it never starts, stops or modifies a process - it only opens
/// short probe connections and, when a health path is given, issues one HTTP
/// GET per probe.
/// </summary>
[McpServerToolType]
public sealed class PortWaitTool
{
    private const int PollIntervalMs = 250;
    private const int MinTimeoutMs = 100;
    private const int MaxTimeoutMs = 600_000;
    private const int HttpAttemptTimeoutMs = 2_000;

    private readonly ILogger<PortWaitTool>? _logger;

    public PortWaitTool(ILogger<PortWaitTool>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// Waits until the requested ports are ready (mode <c>all</c>: every one,
    /// mode <c>any</c>: at least one) or the timeout elapses, whichever comes
    /// first. A timeout returns an unsatisfied result rather than throwing.
    /// </summary>
    [McpServerTool(Name = "port_wait"), Description("Wait until one or more local TCP ports accept connections. `mode` 'all' (default) waits for every port, 'any' returns once at least one is ready. Always bounded by `timeoutMs` (default 60000, clamped 100-600000): on timeout it returns satisfied=false with per-port status instead of throwing. Optional `healthPath` (e.g. '/health') requires an HTTP 2xx from http://127.0.0.1:<port><path> before a port counts as ready. Read-only: it never starts or kills processes.")]
    public async Task<PortWaitResult> WaitAsync(
        [Description("Ports to wait for, e.g. [4417, 4427]. Each must be 1-65535; duplicates are collapsed.")] int[] ports,
        [Description("'all' (default) waits until every port is ready; 'any' returns as soon as one is.")] string mode = "all",
        [Description("Overall timeout in milliseconds, default 60000, clamped to 100-600000. The call never waits forever.")] int timeoutMs = 60_000,
        [Description("Optional HTTP path, e.g. '/health'. When set, a port is ready only when TCP accepts AND that path answers 2xx.")] string? healthPath = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedMode = NormalizeMode(mode);
        var distinctPorts = ValidatePorts(ports);
        var effectiveTimeoutMs = Math.Clamp(timeoutMs, MinTimeoutMs, MaxTimeoutMs);
        var normalizedHealthPath = NormalizeHealthPath(healthPath);

        using var http = normalizedHealthPath is null
            ? null
            : new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                Timeout = TimeSpan.FromMilliseconds(HttpAttemptTimeoutMs)
            };

        var stopwatch = Stopwatch.StartNew();
        var readyAfterMs = new Dictionary<int, long>();
        var lastErrors = new Dictionary<int, string>();
        var satisfied = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var port in distinctPorts)
            {
                if (readyAfterMs.ContainsKey(port))
                {
                    continue;
                }

                var remainingMs = effectiveTimeoutMs - stopwatch.ElapsedMilliseconds;
                var outcome = await ProbeAsync(port, normalizedHealthPath, http, remainingMs, cancellationToken);
                if (outcome.Ready)
                {
                    readyAfterMs[port] = stopwatch.ElapsedMilliseconds;
                }
                else if (outcome.Error is not null)
                {
                    lastErrors[port] = outcome.Error;
                }
            }

            satisfied = normalizedMode == "all"
                ? readyAfterMs.Count == distinctPorts.Length
                : readyAfterMs.Count > 0;
            if (satisfied)
            {
                break;
            }

            var remaining = effectiveTimeoutMs - stopwatch.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                break;
            }

            await Task.Delay((int)Math.Min(PollIntervalMs, remaining), cancellationToken);
        }

        return BuildResult(satisfied, normalizedMode, effectiveTimeoutMs, stopwatch, distinctPorts, readyAfterMs, lastErrors);
    }

    private async Task<ProbeOutcome> ProbeAsync(
        int port,
        string? healthPath,
        HttpClient? http,
        long remainingMs,
        CancellationToken cancellationToken)
    {
        if (!DashboardPort.IsLoopbackListening(port))
        {
            return new ProbeOutcome(false, "no loopback listener accepted a connection");
        }

        if (healthPath is null || http is null)
        {
            return new ProbeOutcome(true, null);
        }

        // The HTTP read is bounded by both the client timeout and what is left
        // of the overall deadline, so a slow endpoint can never overrun the call.
        using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptTimeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(remainingMs, 1, HttpAttemptTimeoutMs)));

        try
        {
            using var response = await http.GetAsync(
                $"http://127.0.0.1:{port}{healthPath}",
                HttpCompletionOption.ResponseHeadersRead,
                attemptTimeout.Token);
            return response.IsSuccessStatusCode
                ? new ProbeOutcome(true, null)
                : new ProbeOutcome(false, $"HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogDebug(
                "port_wait: health probe on port {Port} did not answer within the attempt budget",
                port);
            return new ProbeOutcome(false, "HTTP probe timed out");
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogDebug(ex, "port_wait: health probe on port {Port} failed", port);
            return new ProbeOutcome(false, ex.Message);
        }
    }

    private static PortWaitResult BuildResult(
        bool satisfied,
        string mode,
        int timeoutMs,
        Stopwatch stopwatch,
        int[] ports,
        Dictionary<int, long> readyAfterMs,
        Dictionary<int, string> lastErrors)
    {
        var entries = new List<PortWaitEntry>(ports.Length);
        foreach (var port in ports)
        {
            var ready = readyAfterMs.TryGetValue(port, out var readyAfter);
            entries.Add(new PortWaitEntry(
                port,
                ready,
                ready ? readyAfter : null,
                ready ? null : lastErrors.GetValueOrDefault(port)));
        }

        return new PortWaitResult(satisfied, mode, timeoutMs, stopwatch.ElapsedMilliseconds, entries);
    }

    private static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return "all";
        }

        var normalized = mode.Trim().ToLowerInvariant();
        return normalized is "all" or "any"
            ? normalized
            : throw new ArgumentException($"Unknown mode '{mode}'. Use 'all' or 'any'.", nameof(mode));
    }

    private static int[] ValidatePorts(int[]? ports)
    {
        if (ports is null || ports.Length == 0)
        {
            throw new ArgumentException("At least one port is required.", nameof(ports));
        }

        var invalid = ports.Where(port => port is < 1 or > 65535).ToList();
        if (invalid.Count > 0)
        {
            throw new ArgumentException(
                $"Invalid port(s): {string.Join(", ", invalid)}. Ports must be 1-65535.",
                nameof(ports));
        }

        return ports.Distinct().ToArray();
    }

    private static string? NormalizeHealthPath(string? healthPath)
    {
        if (string.IsNullOrWhiteSpace(healthPath))
        {
            return null;
        }

        var trimmed = healthPath.Trim();
        return trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
    }

    private readonly record struct ProbeOutcome(
        bool Ready,
        string? Error);
}
