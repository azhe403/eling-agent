namespace Eling.Core.Apiker;

/// <summary>
/// The one reimport schedule a module's URL sources share. Old data may carry
/// a different schedule per source; this reads the one it means.
/// </summary>
public static class ApikerSchedule
{
    /// <summary>
    /// The shortest reimport cadence, in minutes. The dashboard's
    /// MIN_SCHEDULE_MINUTES mirrors it; a schedule below it is raised to it.
    /// </summary>
    public const int MinimumIntervalMinutes = 60;

    /// <summary>
    /// On when any URL source is on, with the interval of the first enabled
    /// source, else the first stored interval, else the minimum. Never below
    /// the minimum.
    /// </summary>
    public static ApikerEffectiveSchedule Effective(IEnumerable<ApikerSpecSource> sources)
    {
        var url = sources.Where(s => s.Kind == "url").ToList();
        var enabled = url.Where(s => s.ScheduleEnabled).ToList();
        var interval = enabled.Select(s => s.IntervalMinutes).FirstOrDefault(i => i is not null)
            ?? url.Select(s => s.IntervalMinutes).FirstOrDefault(i => i is not null)
            ?? MinimumIntervalMinutes;
        return new ApikerEffectiveSchedule(enabled.Count > 0, Math.Max(MinimumIntervalMinutes, interval));
    }
}
