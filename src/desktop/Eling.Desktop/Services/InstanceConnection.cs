using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Serilog;
using Serilog.Events;

namespace Eling.Desktop.Services;

/// <summary>
/// One instance's address resolution and health probing. A probe never starts a
/// backend; only <see cref="ResolveAsync"/> with spawning allowed can, and only
/// for the local instance.
/// </summary>
public sealed class InstanceConnection : IDisposable
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    private readonly ILocalBackend _localBackend;
    private readonly Func<HttpClient>? _httpClientFactory;
    private HttpClient? _httpClient;
    private InstanceStatus _status = InstanceStatus.Unknown;
    private bool _disposed;

    public InstanceConnection(
        ElingInstance instance,
        ILocalBackend localBackend,
        Func<HttpClient>? httpClientFactory = null)
    {
        Instance = instance;
        _localBackend = localBackend;
        _httpClientFactory = httpClientFactory;
    }

    public ElingInstance Instance { get; }

    /// <summary>The last address a resolve produced, or null before the first one.</summary>
    public string? BaseUrl { get; private set; }

    public InstanceStatus Status
    {
        get => _status;
        private set
        {
            if (_status == value)
            {
                return;
            }

            _status = value;
            StatusChanged?.Invoke();
        }
    }

    /// <summary>Round trip of the last health check that answered; null after one that did not.</summary>
    public int? LatencyMs { get; private set; }

    public event Action? StatusChanged;

    /// <summary>
    /// Resolves this instance's base URL. Only the local instance can spawn, and
    /// only when <paramref name="allowSpawn"/> is true.
    /// </summary>
    public async Task<string?> ResolveAsync(bool allowSpawn, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!Instance.IsLocal)
        {
            if (!InstanceUrl.TryNormalize(Instance.Url, out var url, out var error))
            {
                Log.Warning("Instance {Instance} has an unusable address: {Error}", Instance.Id, error);
                return null;
            }

            BaseUrl = url;
            return url;
        }

        if (allowSpawn)
        {
            var started = await _localBackend.EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
            BaseUrl = started;
            return started;
        }

        var found = await _localBackend.ProbeAsync([4417, 4317], cancellationToken).ConfigureAwait(false);
        if (found is not null)
        {
            BaseUrl = found;
        }

        return found;
    }

    /// <summary>
    /// Checks whether this instance answers. Local instances are probed through
    /// <see cref="ILocalBackend"/>; remote ones through <c>GET {url}/health</c>.
    /// </summary>
    public async Task<InstanceStatus> ProbeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Instance.IsLocal)
        {
            var found = await _localBackend.ProbeAsync([4417, 4317], cancellationToken).ConfigureAwait(false);
            int? latency = null;
            if (found is not null)
            {
                // Timed against the found port only, so a closed first port does not count as ping.
                var timer = Stopwatch.StartNew();
                if (await _localBackend.ProbeAsync([new Uri(found).Port], cancellationToken).ConfigureAwait(false) is not null)
                {
                    latency = ElapsedMs(timer);
                }
            }

            LatencyMs = latency;

            Status = found is null ? InstanceStatus.Offline : InstanceStatus.Online;
            return Status;
        }

        if (!InstanceUrl.TryNormalize(Instance.Url, out var url, out var error))
        {
            Log.Write(OutageLevel, "Instance {Instance} has an unusable address: {Error}", Instance.Id, error);
            LatencyMs = null;
            Status = InstanceStatus.Offline;
            return Status;
        }

        try
        {
            var timer = Stopwatch.StartNew();
            var healthy = await IsHealthyAsync(url, cancellationToken).ConfigureAwait(false);
            LatencyMs = healthy ? ElapsedMs(timer) : null;
            Status = healthy ? InstanceStatus.Online : InstanceStatus.Offline;
        }
        catch (AccessRefusedException ex)
        {
            Log.Write(OutageLevel, ex, "Access refused the service token for instance {Instance}", Instance.Id);
            LatencyMs = null;
            Status = InstanceStatus.AccessRefused;
        }
        catch (AccessRequiredException ex)
        {
            Log.Write(OutageLevel, ex, "Instance {Instance} is behind Access and has no service token", Instance.Id);
            LatencyMs = null;
            Status = InstanceStatus.AccessRequired;
        }

        return Status;
    }

    /// <summary>A warning when an outage starts; the repeats of every later tick stay at debug.</summary>
    private LogEventLevel OutageLevel =>
        Status is InstanceStatus.Online or InstanceStatus.Unknown ? LogEventLevel.Warning : LogEventLevel.Debug;

    private static int ElapsedMs(Stopwatch timer) => (int)Math.Round(timer.Elapsed.TotalMilliseconds);

    private async Task<bool> IsHealthyAsync(string baseUrl, CancellationToken cancellationToken)
    {
        var url = $"{baseUrl}/health";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            using var response = await Http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the probe's own 3 s timeout lands here; a cancellation the
            // caller asked for is not a health verdict and stays an exception.
            Log.Debug("Health probe to {Url} timed out after {Timeout}s", url, ProbeTimeout.TotalSeconds);
            return false;
        }
        catch (OperationCanceledException)
        {
            // The caller asked for this cancellation; propagate it instead of
            // reporting a spurious Offline.
            throw;
        }
        catch (Exception ex) when (ex is AccessRefusedException or AccessRequiredException)
        {
            // Not an outage: ProbeAsync reports it as its own status.
            throw;
        }
        catch (Exception ex)
        {
            Log.Write(OutageLevel, ex, "Health probe to {Url} failed", url);
            return false;
        }
    }

    private HttpClient Http => _httpClient ??= _httpClientFactory?.Invoke() ?? new HttpClient();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient?.Dispose();
        _httpClient = null;
        StatusChanged = null;
    }
}
