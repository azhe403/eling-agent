using System.Text.Json;
using Eling.Core.Shell;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Shell;

/// <summary>
/// Streams a job log to the dashboard as server-sent events. The first frame is
/// the current tail (<c>reset</c>), later frames carry only new complete lines,
/// and an <c>end</c> event closes the stream when the job has finished. It is a
/// thin loop over <see cref="ShellJobStore.ReadTail"/> with a byte offset, so
/// it shares the log reader's rules for unfinished lines and long lines.
/// </summary>
public static class ShellJobLogStream
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The caller has already confirmed the job exists.</summary>
    public static async Task WriteAsync(HttpContext context, ShellJobStore store, string id, int tail, ILogger logger, CancellationToken ct)
    {
        context.Response.Headers.ContentType = "text/event-stream";
        // no-transform is what keeps the dashboard's dev proxy from gzipping the
        // stream: a compressed SSE response is held back until it fills a block,
        // so the log would not show until the job wrote a lot.
        context.Response.Headers.CacheControl = "no-cache, no-transform";
        context.Response.Headers.Connection = "keep-alive";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            if (await SendBacklogAsync(context, store, id, tail, ct) is not { } offset)
            {
                return;
            }

            var lastWrite = DateTime.UtcNow;

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(Interval, ct);

                ShellJobLogTail read;
                do
                {
                    read = store.ReadTail(id, 2_000, 262_144, contains: null, sinceOffset: offset);
                    offset = read.NextOffset;
                    if (read.Lines.Length > 0)
                    {
                        await SendAsync(context, null, new Frame(false, read.Lines, read.Status.ToString()), ct);
                        lastWrite = DateTime.UtcNow;
                    }
                }
                while (read.Truncated);

                // The status was read before the lines, so a finished job's
                // last complete or unfinished line is already in this read.
                if (read.Status != ShellJobStatus.Running)
                {
                    await SendAsync(context, "end", new End(read.Status.ToString()), ct);
                    return;
                }

                if (DateTime.UtcNow - lastWrite >= PingEvery)
                {
                    await context.Response.WriteAsync(": ping\n\n", ct);
                    await context.Response.Body.FlushAsync(ct);
                    lastWrite = DateTime.UtcNow;
                }
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug("Shell job log stream for {JobId} closed by the client", id);
        }
        catch (KeyNotFoundException ex)
        {
            logger.LogInformation(ex, "Shell job {JobId} was forgotten while its log stream was open", id);
            await TryEndAsync(context, "Forgotten", logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // The log vanished or shrank under the stream; the dashboard
            // reloads the log once, so end cleanly rather than loop on a bad offset.
            logger.LogWarning(ex, "Shell job {JobId} log stream ended: the log became unavailable", id);
            await TryEndAsync(context, "Unavailable", logger);
        }
    }

    /// <summary>The offset to follow from, or null when the job is already finished and the stream has ended.</summary>
    private static async Task<long?> SendBacklogAsync(HttpContext context, ShellJobStore store, string id, int tail, CancellationToken ct)
    {
        // The length is read before the tail on purpose: the log only grows, so
        // an offset behind this length proves an unfinished line existed at the
        // time of the tail read, and that line is dropped here and delivered
        // whole by the first incremental frame instead of twice.
        var length = LogLength(store, id);
        var backlog = store.ReadTail(id, tail, 65_536);
        var lines = backlog.Lines;
        if (backlog.Status == ShellJobStatus.Running && backlog.NextOffset < length && lines.Length > 0)
        {
            lines = lines[..^1];
        }

        await SendAsync(context, null, new Frame(true, lines, backlog.Status.ToString()), ct);
        if (backlog.Status != ShellJobStatus.Running)
        {
            await SendAsync(context, "end", new End(backlog.Status.ToString()), ct);
            return null;
        }

        return backlog.NextOffset;
    }

    private static long LogLength(ShellJobStore store, string id)
    {
        var path = store.Get(id)?.LogPath;
        return path is not null && File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    private static async Task SendAsync<T>(HttpContext context, string? name, T payload, CancellationToken ct)
    {
        var prefix = name is null ? "" : $"event: {name}\n";
        await context.Response.WriteAsync($"{prefix}data: {JsonSerializer.Serialize(payload, JsonOptions)}\n\n", ct);
        await context.Response.Body.FlushAsync(ct);
    }

    private static async Task TryEndAsync(HttpContext context, string status, ILogger logger)
    {
        try
        {
            await SendAsync(context, "end", new End(status), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Shell job log stream end event not delivered; the client is gone");
        }
    }

    private sealed record Frame(
        bool Reset,
        string[] Lines,
        string Status);

    private sealed record End(string Status);
}
