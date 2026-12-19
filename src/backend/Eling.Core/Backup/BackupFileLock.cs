using Microsoft.Extensions.Logging;

namespace Eling.Core.Backup;

/// <summary>
/// A cross-process advisory lock over the backup mirror, held by an open file
/// handle. Two Eling backends on one machine share the mirror, so an
/// in-process semaphore is not enough: the second process would run git
/// against the same index and the loser would hit index.lock.
/// </summary>
/// <remarks>
/// The lock is the OS file sharing mode (FileShare.None), so it is released
/// when the handle closes - a crashed holder never leaves a stale lock.
/// </remarks>
public sealed class BackupFileLock : IAsyncDisposable
{
    private readonly FileStream _stream;

    private BackupFileLock(FileStream stream)
    {
        _stream = stream;
    }

    /// <summary>
    /// Takes the exclusive lock on <paramref name="lockFilePath"/>, retrying
    /// until <paramref name="timeout"/> runs out. Returns null when another
    /// process kept it for the whole window.
    /// </summary>
    public static async Task<BackupFileLock?> AcquireAsync(
        string lockFilePath,
        TimeSpan timeout,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockFilePath);

        var fullPath = Path.GetFullPath(lockFilePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            try
            {
                var stream = new FileStream(
                    fullPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
                return new BackupFileLock(stream);
            }
            catch (IOException ex) when (DateTimeOffset.UtcNow < deadline)
            {
                // Expected contention, not a failure: the retry is the handling.
                logger?.LogDebug(ex, "Backup mirror lock is held by another process; retrying.");
                await Task.Delay(250, cancellationToken);
            }
            catch (IOException)
            {
                logger?.LogWarning("Timed out waiting for the backup mirror lock at {Path}.", fullPath);
                return null;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _stream.Dispose();
        return ValueTask.CompletedTask;
    }
}
