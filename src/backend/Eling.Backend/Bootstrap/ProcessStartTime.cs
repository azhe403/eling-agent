using System.Diagnostics;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Returns the current process start time as <see cref="DateTimeOffset"/>.
/// Falls back to "now" when the underlying <c>Process.StartTime</c> probe
/// is denied (e.g. on some sandboxed environments).
/// </summary>
public static class ProcessStartTime
{
    public static DateTimeOffset Get()
    {
        try
        {
            return new DateTimeOffset(Process.GetCurrentProcess().StartTime);
        }
        catch
        {
            return DateTimeOffset.Now;
        }
    }

    /// <summary>
    /// Tries to read the current process start time as UTC ticks. Returns true
    /// with the ticks on success; false with <paramref name="ticks"/> set to 0
    /// when the underlying <c>Process.StartTime</c> probe is denied.
    /// </summary>
    public static bool TryGetUtcTicks(out long ticks)
    {
        try
        {
            ticks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
            return true;
        }
        catch
        {
            ticks = 0;
            return false;
        }
    }
}
