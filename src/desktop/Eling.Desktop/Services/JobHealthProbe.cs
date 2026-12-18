using System.Net.Http;
using System.Text.RegularExpressions;

namespace Eling.Desktop.Services;

/// <summary>Health of a job's own endpoint or log, never a change of its status.</summary>
public sealed record JobHealth(string Kind, string Label, string Summary)
{
    public bool IsBad => Kind != "ok";

    public static readonly JobHealth Unreachable =
        new("unreachable", "health: unreachable", "The endpoint did not answer on /hc, /health or /healthz.");
}

/// <summary>
/// Probes the local port a command serves on, with the same standard paths as
/// the dashboard. Log parsing is the fallback for commands that serve nothing.
/// </summary>
public sealed partial class JobHealthProbe(Func<HttpClient>? clientFactory = null)
{
    public static readonly string[] Paths = ["/hc", "/health", "/healthz"];

    [GeneratedRegex(@"https?://([a-z0-9.-]+|\*|\[[0-9a-f:]+\]):(\d{2,5})", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitUrl();

    [GeneratedRegex(@"(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\*):(\d{2,5})\b", RegexOptions.IgnoreCase)]
    private static partial Regex LoopbackPort();

    [GeneratedRegex(@"(?:--port[= ]|-p\s|--urls[= ]\S*?:)(\d{2,5})\b", RegexOptions.IgnoreCase)]
    private static partial Regex PortFlag();

    [GeneratedRegex(
        @"(dotnet watch.*(fix the error|press ctrl\+c)|error CS\d{4}|\d+ Error\(s\)|unhandled exception|segmentation fault|stack overflow|fatal error|panic:|process (crashed|terminated))",
        RegexOptions.IgnoreCase)]
    private static partial Regex Failure();

    [GeneratedRegex(@"(build succeeded|compiled successfully|ready in \d|application started|now listening on)", RegexOptions.IgnoreCase)]
    private static partial Regex Recovered();

    /// <summary>The local base URL a command serves on, or null when it names no port.</summary>
    public static string? ParseTarget(string command)
    {
        var explicitUrl = ExplicitUrl().Match(command);
        if (explicitUrl.Success)
        {
            var host = explicitUrl.Groups[1].Value;
            if (host is "*" or "0.0.0.0") host = "127.0.0.1";
            return $"http://{host}:{explicitUrl.Groups[2].Value}";
        }

        var loopback = LoopbackPort().Match(command);
        if (loopback.Success) return $"http://127.0.0.1:{loopback.Groups[1].Value}";

        var flag = PortFlag().Match(command);
        return flag.Success ? $"http://127.0.0.1:{flag.Groups[1].Value}" : null;
    }

    /// <summary>The last failure in the log, or null when there is none or it was fixed.</summary>
    public static JobHealth? FromLog(string logText)
    {
        if (string.IsNullOrWhiteSpace(logText)) return null;

        var lines = logText.Split('\n');
        var lastFailure = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (Failure().IsMatch(lines[i])) lastFailure = i;
        }

        if (lastFailure < 0) return null;

        for (var i = lastFailure + 1; i < lines.Length; i++)
        {
            if (Recovered().IsMatch(lines[i])) return null;
        }

        var line = lines[lastFailure].Trim();
        var summary = line.Length > 160 ? line[..159] + "…" : line;
        var kind = line.Contains("exception", StringComparison.OrdinalIgnoreCase) ? "exception" : "build-error";
        return new JobHealth(kind, $"log: {(kind == "exception" ? "exception" : "build error")}", summary);
    }

    /// <summary>Tries the standard paths in order; a 2xx wins, otherwise the last answer is reported.</summary>
    public async Task<JobHealth> ProbeAsync(string baseUrl, CancellationToken cancellationToken = default)
    {
        using var client = clientFactory?.Invoke() ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var last = JobHealth.Unreachable;
        foreach (var path in Paths)
        {
            try
            {
                using var response = await client.GetAsync(baseUrl + path, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    return new JobHealth("ok", $"health: ok {path}", $"{baseUrl}{path} answered {(int)response.StatusCode}.");
                }

                last = new JobHealth(
                    "non-2xx",
                    $"health: HTTP {(int)response.StatusCode} {path}",
                    $"{baseUrl}{path} answered {(int)response.StatusCode}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Expected while the server is down or slow: try the next path.
                last = JobHealth.Unreachable;
            }
        }

        return last;
    }
}
