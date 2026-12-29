using System.Diagnostics;

namespace DevRelay;

/// <summary>
/// Marks a slot as serving while a backend started from it is alive.
/// </summary>
/// <remarks>One file per backend pid. Markers of dead pids are deleted on read, so a crashed relay cannot keep a slot locked.</remarks>
internal static class DevSlotMarkers
{
    private const string Prefix = ".serving-";

    public static void Mark(string slotDir, int pid)
    {
        Directory.CreateDirectory(slotDir);
        File.WriteAllText(Path.Combine(slotDir, Prefix + pid), "");
    }

    public static void Unmark(string slotDir, int pid) => File.Delete(Path.Combine(slotDir, Prefix + pid));

    /// <summary>True while any live backend (from any relay) runs from the slot.</summary>
    public static bool IsServing(string slotDir)
    {
        if (!Directory.Exists(slotDir)) return false;

        var serving = false;
        foreach (var file in Directory.EnumerateFiles(slotDir, Prefix + "*"))
        {
            var name = Path.GetFileName(file);
            if (!int.TryParse(name.AsSpan(Prefix.Length), out var pid) || !IsAlive(pid))
            {
                File.Delete(file);
                continue;
            }

            serving = true;
        }

        return serving;
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
