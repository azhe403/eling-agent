namespace Eling.Core.Apiker;

/// <summary>
/// The one reimport schedule a module's URL sources share. Old data may carry
/// a different schedule per source; this reads the one it means.
/// </summary>
public static class ApikerSchedule
{
    /// <summary>
    /// On when any URL source is on, with the interval of the first enabled
    /// source, else the first stored interval, else 60. Never below 60.
    /// </summary>
    public static ApikerEffectiveSchedule Effective(IEnumerable<ApikerSpecSource> sources)
    {
        var url = sources.Where(s => s.Kind == "url").ToList();
        var enabled = url.Where(s => s.ScheduleEnabled).ToList();
        var interval = enabled.Select(s => s.IntervalMinutes).FirstOrDefault(i => i is not null)
            ?? url.Select(s => s.IntervalMinutes).FirstOrDefault(i => i is not null)
            ?? 60;
        return new ApikerEffectiveSchedule(enabled.Count > 0, Math.Max(60, interval));
    }
}
