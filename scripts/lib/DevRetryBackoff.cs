namespace DevRelay;

/// <summary>
/// Retry delays for failed builds and respawned backends.
/// </summary>
/// <remarks>The first retry is 5 s, doubling per failure up to 5 min. Pure so it can be tested.</remarks>
internal static class DevRetryBackoff
{
    private static readonly double BaseSeconds = 5;
    private static readonly double CapSeconds = 300;

    /// <summary>Delay before retry number <paramref name="failures"/>; zero when nothing failed.</summary>
    public static TimeSpan Delay(int failures)
    {
        if (failures <= 0) return TimeSpan.Zero;
        var seconds = BaseSeconds * Math.Pow(2, Math.Min(failures - 1, 16));
        return TimeSpan.FromSeconds(Math.Min(seconds, CapSeconds));
    }

    /// <summary>True for failures 1, 2, 4, 8, ... so a long outage logs a few lines, not one per retry.</summary>
    public static bool ShouldLog(int failures) => failures > 0 && (failures & (failures - 1)) == 0;
}
