using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Applies a release update in place, following the self-update specification:
/// pick the platform asset of the newest non-draft release, gate on the version
/// on disk, download, verify the published SHA-256 digest, extract into a
/// staging directory, then swap the dashboard UI first and the binary last.
///
/// <para>
/// On Windows a running image can be renamed but not overwritten, so the swap
/// never overwrites: the running file is renamed aside (<c>.old-&lt;pid&gt;</c>) and
/// the new one takes its name. When even the rename is refused, the staged
/// binary is parked as <c>.pending-update</c> and applied at the next startup.
/// </para>
/// </summary>
public sealed class SelfUpdateEngine
{
    /// <summary>Staging root inside the install directory (swept at startup).</summary>
    public const string UpdateDirectoryName = ".eling-update";

    /// <summary>Lock file that serializes concurrent installs.</summary>
    public const string LockFileName = ".eling-update.lock";

    /// <summary>Suffix of a staged binary that the next startup applies.</summary>
    public const string PendingSuffix = ".pending-update";

    /// <summary>Infix of a swapped-aside file (<c>.old-&lt;pid&gt;</c>).</summary>
    public const string OldFileMarker = ".old-";

    /// <summary>Folder next to the binary that carries the dashboard export.</summary>
    public const string DashboardUiDirectoryName = "eling-dashboard-ui";

    /// <summary>Entry that proves a dashboard export is complete.</summary>
    public const string DashboardIndexFileName = "index.html";

    private readonly GitHubReleaseClient _gitClient;
    private readonly LastUpdateStore _lastStore;
    private readonly ILogger<SelfUpdateEngine> _logger;
    private readonly TimeProvider _time;
    private readonly string _installDirectory;
    private readonly string _currentVersion;

    public SelfUpdateEngine(
        GitHubReleaseClient client,
        LastUpdateStore marker,
        ILogger<SelfUpdateEngine> logger,
        string? installDirectory = null,
        string? currentVersion = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(logger);

        _gitClient = client;
        _lastStore = marker;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _installDirectory = installDirectory ?? AppContext.BaseDirectory;
        _currentVersion = currentVersion ?? UpdateChecker.ResolveCurrentVersion();
    }

    /// <summary>Directory the running binary lives in and the update replaces.</summary>
    public string InstallDirectory => _installDirectory;

    /// <summary>Version of the code executing right now.</summary>
    public string CurrentVersion => _currentVersion;

    /// <summary>Name of the backend binary on this platform.</summary>
    public static string BinaryFileName => OperatingSystem.IsWindows() ? "eling-backend.exe" : "eling-backend";

    /// <summary>Whether this directory looks like an installed release.</summary>
    public static bool IsInstalledLayout(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        if (File.Exists(Path.Combine(directory, DashboardUiDirectoryName, DashboardIndexFileName)))
        {
            return true;
        }

        // A half-finished swap keeps the UI aside or the binary pending; both
        // still mean "this is an install", so a second call finishes the job.
        return Directory.Exists(directory)
            && (Directory.EnumerateDirectories(directory, DashboardUiDirectoryName + ".old-*").Any()
                || File.Exists(Path.Combine(directory, BinaryFileName + PendingSuffix)));
    }

    /// <summary>Whether the install action is supported here (an installed release).</summary>
    public bool IsSupported => IsInstalledLayout(_installDirectory);

    /// <summary>Version on disk: the marker when it is ahead, else the running version.</summary>
    public string InstalledVersion
    {
        get
        {
            var recorded = _lastStore.Read()?.InstalledVersion;
            return !string.IsNullOrWhiteSpace(recorded)
                && SemanticVersionCompare.IsNewer(recorded, _currentVersion)
                ? recorded
                : _currentVersion;
        }
    }

    /// <summary>Whether the binary on disk is newer than the running code.</summary>
    public bool RestartRequired => SemanticVersionCompare.IsNewer(InstalledVersion, _currentVersion);

    /// <summary>The last recorded update outcome, if any.</summary>
    public LastUpdateRecord? LastUpdate => _lastStore.Read();

    /// <summary>Platform asset name, or <c>null</c> when this platform is unpublished.</summary>
    public static string? AssetNameFor(
        bool isWindows,
        bool isLinux,
        bool isMacOs,
        Architecture architecture)
    {
        var arch = architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };
        if (arch is null)
        {
            return null;
        }

        if (isWindows)
        {
            return $"eling-backend-win-{arch}.zip";
        }

        if (isLinux)
        {
            return $"eling-backend-linux-{arch}.tar.gz";
        }

        return isMacOs ? $"eling-backend-osx-{arch}.tar.gz" : null;
    }

    /// <summary>Asset name for the process that is running now.</summary>
    public static string? AssetNameForThisPlatform()
        => AssetNameFor(
            OperatingSystem.IsWindows(),
            OperatingSystem.IsLinux(),
            OperatingSystem.IsMacOS(),
            RuntimeInformation.ProcessArchitecture);

    /// <summary>
    /// Projects a checked status into the result shape the dashboard renders:
    /// versions, whether an update is available for what is on disk, and
    /// whether a restart is still owed.
    /// </summary>
    public SelfUpdateResult Describe(UpdateStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        var installed = InstalledVersion;
        var restart = SemanticVersionCompare.IsNewer(installed, _currentVersion);
        var latest = status.LatestVersion;
        var available = !string.IsNullOrWhiteSpace(latest)
            && SemanticVersionCompare.IsNewer(latest, installed);
        var last = LastUpdate;
        var supported = IsSupported;

        var message = !supported
            ? "This Eling instance runs from a source checkout, so it has no installed release to replace."
            : restart
                ? $"Eling {installed} is installed. The running process still executes {_currentVersion} until Eling restarts."
                : available
                    ? $"Eling {latest} is available (installed {installed})."
                    : $"Eling is up to date ({installed}).";

        return new SelfUpdateResult
        {
            Status = !supported
                ? SelfUpdateStatus.Unsupported
                : available
                    ? SelfUpdateStatus.Planned
                    : SelfUpdateStatus.UpToDate,
            CurrentVersion = _currentVersion,
            InstalledVersion = installed,
            LatestVersion = latest,
            UpdateAvailable = available,
            RestartRequired = restart,
            ReleaseUrl = status.ReleaseUrl,
            AssetName = AssetNameForThisPlatform(),
            InstallDirectory = _installDirectory,
            AppliedAt = last?.AppliedAt,
            Message = message,
            NextStep = restart
                ? "Restart the agent host (or reconnect the eling MCP server) to run the new binary."
                : null,
        };
    }

    /// <summary>
    /// Applies the newest release. With <paramref name="dryRun"/> nothing is
    /// downloaded or written; the result only says what would happen.
    /// </summary>
    public async Task<SelfUpdateResult> ApplyAsync(
        bool dryRun,
        IProgress<SelfUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new SelfUpdateProgress
        {
            Phase = SelfUpdatePhase.Checking,
            Percent = 2,
            Message = "Checking the latest release…",
        });

        if (!IsSupported)
        {
            return Unsupported(
                "This Eling instance runs from a source checkout, so there is no installed release to replace. Install Eling first, then update from the installed copy.");
        }

        ReleaseCandidate? release;
        try
        {
            release = await _gitClient.GetLatestAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Self-update could not reach GitHub Releases");
            return Failed("Could not reach GitHub Releases. Check the connection and try again.", null);
        }

        if (release is null)
        {
            return Failed("Could not read the latest release from GitHub. Try again later.", null);
        }

        var assetName = AssetNameForThisPlatform();
        var asset = assetName is null
            ? null
            : release.Assets.FirstOrDefault(a => string.Equals(a.Name, assetName, StringComparison.Ordinal));
        if (asset is null)
        {
            return Unsupported(
                $"Release {release.Tag} has no asset for this platform ({assetName ?? RuntimeInformation.RuntimeIdentifier}).");
        }

        var installed = InstalledVersion;
        if (!SemanticVersionCompare.IsNewer(release.Tag, installed))
        {
            var restart = SemanticVersionCompare.IsNewer(installed, _currentVersion);
            progress?.Report(new SelfUpdateProgress { Phase = SelfUpdatePhase.UpToDate, Percent = 100 });
            return new SelfUpdateResult
            {
                Status = SelfUpdateStatus.UpToDate,
                CurrentVersion = _currentVersion,
                InstalledVersion = installed,
                LatestVersion = release.Tag,
                UpdateAvailable = false,
                RestartRequired = restart,
                ReleaseUrl = release.Url,
                AssetName = asset.Name,
                InstallDirectory = _installDirectory,
                AppliedAt = LastUpdate?.AppliedAt,
                Message = restart
                    ? $"Eling {installed} is installed. The running process still executes {_currentVersion} until Eling restarts."
                    : $"Eling is up to date ({installed}).",
                NextStep = restart
                    ? "Restart the agent host (or reconnect the eling MCP server) to run the new binary."
                    : null,
            };
        }

        if (dryRun)
        {
            progress?.Report(new SelfUpdateProgress { Phase = SelfUpdatePhase.Checking, Percent = 100 });
            return new SelfUpdateResult
            {
                Status = SelfUpdateStatus.Planned,
                CurrentVersion = _currentVersion,
                InstalledVersion = installed,
                LatestVersion = release.Tag,
                UpdateAvailable = true,
                RestartRequired = false,
                ReleaseUrl = release.Url,
                AssetName = asset.Name,
                InstallDirectory = _installDirectory,
                Message = $"Eling {release.Tag} would be installed over {installed}.",
                NextStep = "Run the update without dry run to apply it.",
            };
        }

        using var updateLock = TryAcquireLock();
        if (updateLock is null)
        {
            return Failed(
                "Another Eling update is already running in this install directory. Wait for it to finish.",
                release.Tag);
        }

        var downloadPath = Path.Combine(
            _installDirectory,
            UpdateDirectoryName,
            "download-" + Guid.NewGuid().ToString("N") + ArchiveExtension(asset.Name));
        var stagingDirectory = Path.Combine(_installDirectory, UpdateDirectoryName, "staging-" + Sanitize(release.Tag));

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(downloadPath)!);

            if (!HasDiskSpace(asset.Size))
            {
                return Failed(
                    $"Not enough free disk space to download and unpack {asset.Name}. Free some space and try again.",
                    release.Tag);
            }

            progress?.Report(new SelfUpdateProgress
            {
                Phase = SelfUpdatePhase.Downloading,
                Percent = 5,
                Message = $"Downloading {asset.Name}…",
            });

            await using (var destination = File.Create(downloadPath))
            {
                var reported = -1;
                var downloaded = await _gitClient.DownloadAsync(
                    asset,
                    destination,
                    bytes =>
                    {
                        if (asset.Size <= 0)
                        {
                            return;
                        }

                        // 5..70 of the bar belongs to the download.
                        var percent = 5 + (int)(bytes * 65 / asset.Size);
                        if (percent != reported)
                        {
                            reported = percent;
                            progress?.Report(new SelfUpdateProgress
                            {
                                Phase = SelfUpdatePhase.Downloading,
                                Percent = Math.Min(percent, 70),
                                Message = $"Downloading {asset.Name}…",
                            });
                        }
                    },
                    cancellationToken);

                if (!downloaded)
                {
                    return Failed($"Could not download {asset.Name} from GitHub. Try again later.", release.Tag);
                }
            }

            progress?.Report(new SelfUpdateProgress
            {
                Phase = SelfUpdatePhase.Verifying,
                Percent = 72,
                Message = "Verifying the download…",
            });

            var digestError = await VerifyDigestAsync(downloadPath, asset, cancellationToken);
            if (digestError is not null)
            {
                return Failed(digestError, release.Tag);
            }

            progress?.Report(new SelfUpdateProgress
            {
                Phase = SelfUpdatePhase.Staging,
                Percent = 78,
                Message = "Unpacking the release…",
            });

            if (Directory.Exists(stagingDirectory))
            {
                Directory.Delete(stagingDirectory, recursive: true);
            }

            Directory.CreateDirectory(stagingDirectory);
            Extract(downloadPath, stagingDirectory);

            var stagedBinary = Path.Combine(stagingDirectory, BinaryFileName);
            var stagedUi = Path.Combine(stagingDirectory, DashboardUiDirectoryName);
            if (!File.Exists(stagedBinary)
                || !File.Exists(Path.Combine(stagedUi, DashboardIndexFileName)))
            {
                return Failed(
                    $"The downloaded release is incomplete: it must contain {BinaryFileName} and {DashboardUiDirectoryName}/{DashboardIndexFileName}.",
                    release.Tag);
            }

            progress?.Report(new SelfUpdateProgress
            {
                Phase = SelfUpdatePhase.Applying,
                Percent = 90,
                Message = "Installing the new version…",
            });

            return Swap(release, stagedBinary, stagedUi);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Self-update failed");
            return Failed($"The update failed: {ex.Message}", release.Tag);
        }
        finally
        {
            TryDeleteFile(downloadPath);
            TryDeleteDirectory(stagingDirectory);
        }
    }

    /// <summary>
    /// Startup hook: applies a parked <c>.pending-update</c> binary before the
    /// host serves anything, then sweeps leftovers. Never throws.
    /// </summary>
    public void ApplyPendingUpdate()
    {
        if (!IsInstalledLayout(_installDirectory))
        {
            return;
        }

        var binary = Path.Combine(_installDirectory, BinaryFileName);
        var pending = binary + PendingSuffix;
        if (!File.Exists(pending))
        {
            return;
        }

        try
        {
            if (File.Exists(binary))
            {
                var aside = binary + OldFileMarker + Environment.ProcessId;
                if (File.Exists(aside))
                {
                    TryDeleteFile(aside);
                }

                File.Move(binary, aside, overwrite: true);
            }

            File.Move(pending, binary, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    binary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            _logger.LogInformation("Applied the pending Eling update at startup");
        }
        catch (Exception ex)
        {
            // The pending file survives for the next attempt.
            _logger.LogWarning(ex, "Could not apply the pending Eling update at startup");
        }
    }

    /// <summary>
    /// Startup sweep: removes swapped-aside files and abandoned staging
    /// directories. A <c>.pending-update</c> file is left for
    /// <see cref="ApplyPendingUpdate"/>. Never throws.
    /// </summary>
    public void Cleanup()
    {
        if (!Directory.Exists(_installDirectory))
        {
            return;
        }

        try
        {
            foreach (var old in Directory.EnumerateFiles(_installDirectory, "*" + OldFileMarker + "*"))
            {
                TryDeleteFile(old);
            }

            foreach (var old in Directory.EnumerateDirectories(_installDirectory, "*" + OldFileMarker + "*"))
            {
                TryDeleteDirectory(old);
            }

            var updateDirectory = Path.Combine(_installDirectory, UpdateDirectoryName);
            if (Directory.Exists(updateDirectory))
            {
                foreach (var leftover in Directory.EnumerateFileSystemEntries(updateDirectory))
                {
                    if (Directory.Exists(leftover))
                    {
                        TryDeleteDirectory(leftover);
                    }
                    else
                    {
                        TryDeleteFile(leftover);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Self-update cleanup left something behind");
        }
    }

    private SelfUpdateResult Swap(ReleaseCandidate release, string stagedBinary, string stagedUi)
    {
        var binary = Path.Combine(_installDirectory, BinaryFileName);
        var ui = Path.Combine(_installDirectory, DashboardUiDirectoryName);
        var pid = Environment.ProcessId;
        var binaryAside = binary + OldFileMarker + pid;
        var uiAside = ui + OldFileMarker + pid;

        // The UI is not locked, so it is replaced first; the binary is renamed
        // into place last. A failed binary step restores the old name and
        // reports staged, never applied.
        try
        {
            if (Directory.Exists(ui))
            {
                TryDeleteDirectory(uiAside);
                Directory.Move(ui, uiAside);
            }

            Directory.Move(stagedUi, ui);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Self-update could not replace the dashboard UI");
            return Failed($"Could not replace the dashboard UI: {ex.Message}", release.Tag);
        }

        try
        {
            if (File.Exists(binary))
            {
                TryDeleteFile(binaryAside);
                File.Move(binary, binaryAside, overwrite: true);
            }

            File.Move(stagedBinary, binary, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    binary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Self-update could not swap the backend binary; staging instead");

            try
            {
                if (File.Exists(binaryAside) && !File.Exists(binary))
                {
                    File.Move(binaryAside, binary);
                }
            }
            catch (Exception restoreError)
            {
                _logger.LogError(restoreError, "Self-update could not restore the previous binary");
            }

            try
            {
                File.Copy(stagedBinary, binary + PendingSuffix, overwrite: true);
            }
            catch (Exception pendingError)
            {
                _logger.LogError(pendingError, "Self-update could not park the pending binary");
                return Failed($"Could not install the update: {ex.Message}", release.Tag);
            }

            var stagedRecord = new LastUpdateRecord
            {
                FromVersion = _currentVersion,
                ToVersion = release.Tag,
                InstalledVersion = release.Tag.TrimStart('v', 'V'),
                AppliedAt = _time.GetUtcNow(),
                Status = SelfUpdateStatus.Staged,
            };
            _lastStore.Write(stagedRecord);
            return new SelfUpdateResult
            {
                Status = SelfUpdateStatus.Staged,
                CurrentVersion = _currentVersion,
                InstalledVersion = stagedRecord.InstalledVersion,
                LatestVersion = release.Tag,
                UpdateAvailable = true,
                RestartRequired = true,
                ReleaseUrl = release.Url,
                AssetName = AssetNameForThisPlatform(),
                InstallDirectory = _installDirectory,
                Message = "The new version is staged and will be applied at the next Eling startup.",
                NextStep = "Restart Eling to finish the update.",
            };
        }

        var record = new LastUpdateRecord
        {
            FromVersion = _currentVersion,
            ToVersion = release.Tag,
            InstalledVersion = release.Tag.TrimStart('v', 'V'),
            AppliedAt = _time.GetUtcNow(),
            Status = SelfUpdateStatus.Applied,
        };
        _lastStore.Write(record);

        return new SelfUpdateResult
        {
            Status = SelfUpdateStatus.Applied,
            CurrentVersion = _currentVersion,
            InstalledVersion = record.InstalledVersion,
            LatestVersion = release.Tag,
            UpdateAvailable = false,
            RestartRequired = true,
            ReleaseUrl = release.Url,
            AssetName = AssetNameForThisPlatform(),
            InstallDirectory = _installDirectory,
            AppliedAt = record.AppliedAt,
            Message = $"Eling {release.Tag} installed. The running process still executes {_currentVersion} until Eling restarts.",
            NextStep = "Restart the agent host (or reconnect the eling MCP server) to run the new binary.",
        };
    }

    private async Task<string?> VerifyDigestAsync(
        string path,
        ReleaseAsset asset,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(asset.Digest))
        {
            _logger.LogWarning(
                "Release asset {Asset} publishes no digest; keeping the HTTPS download unverified",
                asset.Name);
            return null;
        }

        var expected = asset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? asset.Digest["sha256:".Length..].Trim()
            : asset.Digest.Trim();

        await using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(path);
            return $"The downloaded {asset.Name} does not match the published SHA-256 digest; nothing was installed.";
        }

        return null;
    }

    private FileStream? TryAcquireLock()
    {
        try
        {
            Directory.CreateDirectory(_installDirectory);
            return new FileStream(
                Path.Combine(_installDirectory, LockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Self-update could not take the install lock");
            return null;
        }
    }

    private bool HasDiskSpace(long assetSize)
    {
        try
        {
            var full = Path.GetFullPath(_installDirectory);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                return true;
            }

            var required = (assetSize > 0 ? assetSize : 60L * 1024 * 1024) * 3;
            return new DriveInfo(root).AvailableFreeSpace > required;
        }
        catch (Exception ex)
        {
            // An unreadable volume should not block the update by itself; the
            // download failing is the real signal.
            _logger.LogDebug(ex, "Self-update could not read free disk space");
            return true;
        }
    }

    private static void Extract(string archivePath, string destination)
    {
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(archivePath, destination, overwriteFiles: true);
            return;
        }

        using var file = File.OpenRead(archivePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        var root = Path.GetFullPath(destination);
        while (reader.GetNextEntry() is { } entry)
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.Name));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                continue;
            }

            if (entry.EntryType is TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.DataStream is null)
            {
                continue;
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static string ArchiveExtension(string assetName)
        => assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ".zip" : ".tar.gz";

    private static string Sanitize(string tag)
        => string.Concat(tag.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not delete {Path}", path);
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not delete {Path}", path);
        }
    }

    private SelfUpdateResult Failed(string message, string? latest)
        => new()
        {
            Status = SelfUpdateStatus.Failed,
            CurrentVersion = _currentVersion,
            InstalledVersion = InstalledVersion,
            LatestVersion = latest,
            UpdateAvailable = false,
            RestartRequired = RestartRequired,
            AssetName = AssetNameForThisPlatform(),
            InstallDirectory = _installDirectory,
            Message = message,
        };

    private SelfUpdateResult Unsupported(string message)
        => new()
        {
            Status = SelfUpdateStatus.Unsupported,
            CurrentVersion = _currentVersion,
            InstalledVersion = InstalledVersion,
            LatestVersion = null,
            UpdateAvailable = false,
            RestartRequired = RestartRequired,
            AssetName = AssetNameForThisPlatform(),
            InstallDirectory = _installDirectory,
            Message = message,
        };
}
