namespace DevRelay;

/// <summary>
/// The dev build slots (.bin-dev-a ... .bin-dev-h): names, the newest build, and the build target.
/// </summary>
/// <remarks>Slots are created on demand. A build never writes to a slot a live backend runs from. Pure so it can be tested.</remarks>
internal static class DevSlotPool
{
    public const int Capacity = 8;

    public static IReadOnlyList<string> Names { get; } =
        Enumerable.Range(0, Capacity).Select(i => ((char)('a' + i)).ToString()).ToArray();

    /// <summary>The slot with the newest completed build, or null when no slot has a binary.</summary>
    public static string? Newest(IEnumerable<string> names, Func<string, bool> hasBinary, Func<string, DateTime> builtUtc)
    {
        string? newest = null;
        var newestUtc = DateTime.MinValue;
        foreach (var name in names)
        {
            if (!hasBinary(name)) continue;
            var utc = builtUtc(name);
            if (newest == null || utc > newestUtc)
            {
                newest = name;
                newestUtc = utc;
            }
        }

        return newest;
    }

    /// <summary>The first slot a build may write: not the newest build and not in use. Null when every slot is taken.</summary>
    public static string? BuildTarget(IEnumerable<string> names, string? newest, Func<string, bool> isInUse) =>
        names.FirstOrDefault(name => name != newest && !isInUse(name));
}
