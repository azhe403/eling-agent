using System.Runtime.CompilerServices;

namespace Eling.Backend.Apiker;

/// <summary>
/// A bare "tree position changed" signal for the apiker-tree topic; the page
/// re-reads only the tree state. It is derived from the file, so changes made
/// by another host show up too.
/// </summary>
public static class ApikerTreeStateChanges
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    public static async IAsyncEnumerable<bool> WatchAsync(
        ApikerTreeStateStore store,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var last = store.ChangeToken();
        while (true)
        {
            await Task.Delay(CheckInterval, ct);
            var now = store.ChangeToken();
            if (now == last) continue;
            last = now;
            yield return true;
        }
    }
}
