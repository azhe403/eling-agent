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
        ApikerConfigStore configStore,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Presets live in their own file: a preset saved by another window or an
        // agent must refresh the page's tree too. The config holds the query-in-path setting.
        var last = Token(store, configStore);
        while (true)
        {
            await Task.Delay(CheckInterval, ct);
            var now = Token(store, configStore);
            if (now == last) continue;
            last = now;
            yield return true;
        }
    }

    private static string Token(JsonApikerStore store, ApikerConfigStore configStore) =>
        $"{store.ChangeToken()}|{ApikerPresetsStore.ChangeToken(store.StorageDirectory)}|{configStore.ChangeToken()}";
}
