using System.Runtime.CompilerServices;

namespace Eling.Backend.Apiker;

/// <summary>
/// A bare "something changed" signal for the Apiker workspace; the page re-reads
/// the tree itself. It is derived from the files, so edits made by another host
/// show up too. Approval changes are not included: they have their own topic.
/// </summary>
public static class ApikerChanges
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    public static async IAsyncEnumerable<bool> WatchAsync(
        JsonApikerStore store,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Presets live in their own file: a preset saved by another window or an
        // agent must refresh the page's tree too.
        var last = (Index: store.ChangeToken(), Presets: ApikerPresetsStore.ChangeToken(store.StorageDirectory));
        while (true)
        {
            await Task.Delay(CheckInterval, ct);
            var now = (Index: store.ChangeToken(), Presets: ApikerPresetsStore.ChangeToken(store.StorageDirectory));
            if (now == last) continue;
            last = now;
            yield return true;
        }
    }
}
