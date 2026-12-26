namespace Eling.Backend.Agent.Services;

/// <summary>
/// Lets one Eling process at a time change the provider file. The lock file itself stays, because
/// removing it would let two processes lock two different files.
/// </summary>
public static class ProviderFileLock
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(15);

    /// <exception cref="ProviderStoreException">Another process holds the lock, or the folder cannot be written.</exception>
    public static FileStream Acquire(string filePath, ILogger logger)
    {
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The folder of the provider list {Path} cannot be used", filePath);
            throw new ProviderStoreException("The provider list could not be saved. See the backend log for the reason.", ex);
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(filePath + ".lock", options);
            }
            catch (IOException ex)
            {
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > Timeout)
                {
                    logger.LogWarning(ex, "The provider list {Path} stayed locked", filePath);
                    throw new ProviderStoreException("Another Eling process is changing the provider list, so nothing was saved. Try again.", ex);
                }

                Thread.Sleep(RetryDelay);
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogError(ex, "The provider list {Path} cannot be locked", filePath);
                throw new ProviderStoreException("The provider list could not be saved. See the backend log for the reason.", ex);
            }
        }
    }
}
