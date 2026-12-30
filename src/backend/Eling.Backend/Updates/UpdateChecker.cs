using System.Reflection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Orchestrates the update check: serves the cache without network traffic and
/// refreshes it only when stale. An update is offered only when the newest
/// release can be proven newer than the running version, so an unresolvable or
/// unstamped version never produces a false offer.
/// </summary>
public sealed class UpdateChecker : IUpdateChecker, IDisposable
{
    /// <summary>Shortest gap between two real checks, shared with the pump (hourly).</summary>
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    /// <summary>Per-request timeout, shared by every host that registers the client.</summary>
    internal static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);

    private readonly GitHubReleaseClient _githubReleaseClient;
    private readonly FileUpdateCache _fileUpdateCache;
    private readonly ILogger<UpdateChecker> _logger;
    private readonly string _currentVersion;
    private readonly string _channel;
    private readonly LastUpdateStore? _lastUpdate;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UpdateChecker(
        GitHubReleaseClient client,
        FileUpdateCache cache,
        ILogger<UpdateChecker> logger,
        string currentVersion,
        string channel = "prerelease",
        LastUpdateStore? lastUpdate = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(currentVersion);
        ArgumentNullException.ThrowIfNull(channel);

        _githubReleaseClient = client;
        _fileUpdateCache = cache;
        _logger = logger;
        _currentVersion = currentVersion;
        _channel = channel;
        _lastUpdate = lastUpdate;
    }

    /// <summary>Version stamped into the running assembly, empty when unresolvable.</summary>
    public static string ResolveCurrentVersion()
        => typeof(UpdateChecker).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? string.Empty;

    /// <summary>Whether the operator disabled update checks via environment.</summary>
    public static bool IsDisabled()
    {
        var value = Environment.GetEnvironmentVariable("ELING_DISABLE_UPDATE_CHECK");
        return string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public Task<UpdateStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisabled())
        {
            return Task.FromResult(DisabledStatus());
        }

        return Task.FromResult(CachedOrUnknown());
    }

    /// <inheritdoc />
    public async Task<UpdateStatus> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisabled())
        {
            return DisabledStatus();
        }

        if (string.IsNullOrWhiteSpace(_currentVersion))
        {
            return CachedOrUnknown();
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var cached = _fileUpdateCache.GetStatus();
            if (cached is not null && DateTimeOffset.UtcNow - cached.CheckedAt < CheckInterval)
            {
                return Rebase(cached);
            }

            var candidate = await _githubReleaseClient.GetLatestAsync(cancellationToken);
            if (candidate is null)
            {
                return cached is null ? UnknownStatus() : Rebase(cached);
            }

            // Compare against what is on disk: after a swap the running process
            // still reports the old version, and the check must not nag about an
            // update that was just applied. One marker, two consumers.
            var effectiveVersion = EffectiveVersion();
            var status = new UpdateStatus
            {
                CurrentVersion = _currentVersion,
                LatestVersion = candidate.Tag,
                UpdateAvailable = SemanticVersionCompare.IsNewer(candidate.Tag, effectiveVersion),
                ReleaseUrl = candidate.Url,
                ReleaseNotes = candidate.Notes,
                CheckedAt = DateTimeOffset.UtcNow,
                Channel = _channel,
            };
            _fileUpdateCache.SaveStatus(status);
            return status;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// The version the check compares against: what is on disk when the marker
    /// reports a newer install, otherwise the running version.
    /// </summary>
    private string EffectiveVersion()
    {
        var installed = _lastUpdate?.Read()?.InstalledVersion;
        return !string.IsNullOrWhiteSpace(installed)
            && SemanticVersionCompare.IsNewer(installed, _currentVersion)
            ? installed
            : _currentVersion;
    }

    /// <summary>
    /// Serves a cached status computed by whichever process wrote it: this process's
    /// version is stamped in, and "newer" is re-derived against the effective version.
    /// </summary>
    private UpdateStatus Rebase(UpdateStatus cached)
    {
        var newer = !string.IsNullOrWhiteSpace(_currentVersion)
            && !string.IsNullOrWhiteSpace(cached.LatestVersion)
            && SemanticVersionCompare.IsNewer(cached.LatestVersion, EffectiveVersion());
        return cached with { CurrentVersion = _currentVersion, UpdateAvailable = newer };
    }

    private UpdateStatus CachedOrUnknown()
    {
        var cached = _fileUpdateCache.GetStatus();
        return cached is null ? UnknownStatus() : Rebase(cached);
    }

    private UpdateStatus UnknownStatus()
        => new()
        {
            CurrentVersion = _currentVersion,
            CheckedAt = DateTimeOffset.UtcNow,
            Channel = _channel,
        };

    private UpdateStatus DisabledStatus()
        => new()
        {
            CurrentVersion = _currentVersion,
            CheckedAt = DateTimeOffset.UtcNow,
            Channel = "disabled",
        };
}
