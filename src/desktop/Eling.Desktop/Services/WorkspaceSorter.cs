using System;
using System.Collections.Generic;
using System.Linq;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// The same rows in the requested order - the desktop mirror of the
/// dashboard's <c>workspaces/sorting.ts</c>. A key has a natural order (name
/// A-Z, newest heartbeat first, running before offline, biggest RAM/CPU, most
/// recently indexed) and <c>flipped</c> mirrors the whole reading. A missing
/// reading is unknown, not zero: it stays at the bottom in either direction.
/// The name tiebreak always runs A-Z - it only separates rows the key already
/// tied, so it cannot undo the chosen direction.
/// </summary>
public static class WorkspaceSorter
{
    public static List<WorkspaceItemDto> Sort(
        IEnumerable<WorkspaceItemDto> workspaces,
        WorkspaceSortKey sort,
        bool flipped)
    {
        var flip = flipped ? -1 : 1;
        var comparer = Comparer<WorkspaceItemDto>.Create((a, b) =>
        {
            var rank = RankAbove(a, b, sort, flip);
            return rank != 0 ? rank : ByName(a, b);
        });
        return workspaces.OrderBy(workspace => workspace, comparer).ToList();
    }

    private static int ByName(WorkspaceItemDto a, WorkspaceItemDto b) =>
        string.Compare(a.Name, b.Name, StringComparison.InvariantCultureIgnoreCase);

    private static int RankAbove(WorkspaceItemDto a, WorkspaceItemDto b, WorkspaceSortKey sort, int flip)
    {
        switch (sort)
        {
            case WorkspaceSortKey.Name:
                return flip * ByName(a, b);
            case WorkspaceSortKey.Status:
                // Both always have a reading: running (1) ranks above offline (0).
                return flip == 1
                    ? b.IsRunning.CompareTo(a.IsRunning)
                    : a.IsRunning.CompareTo(b.IsRunning);
            case WorkspaceSortKey.Active:
                return RankNullable(HeartbeatTicks(a), HeartbeatTicks(b), flip);
            case WorkspaceSortKey.Memory:
                return RankNullable(a.TotalMemoryBytes, b.TotalMemoryBytes, flip);
            case WorkspaceSortKey.Cpu:
                return RankNullable(a.TotalCpuPercent, b.TotalCpuPercent, flip);
            case WorkspaceSortKey.Indexed:
                return RankNullable(IndexedTicks(a), IndexedTicks(b), flip);
            default:
                return flip * ByName(a, b);
        }
    }

    /// <summary>
    /// Both readings present: the bigger one first in the natural direction,
    /// mirrored when flipped. One missing: it goes last either way. Both
    /// missing: tied.
    /// </summary>
    private static int RankNullable<T>(T? a, T? b, int flip) where T : struct, IComparable<T>
    {
        if (a.HasValue && b.HasValue)
        {
            return flip == 1 ? b.Value.CompareTo(a.Value) : a.Value.CompareTo(b.Value);
        }

        if (a.HasValue) return -1;
        if (b.HasValue) return 1;
        return 0;
    }

    private static long? HeartbeatTicks(WorkspaceItemDto workspace) =>
        workspace.LastHeartbeat == default ? null : workspace.LastHeartbeat.UtcDateTime.Ticks;

    private static long? IndexedTicks(WorkspaceItemDto workspace) =>
        DateTimeOffset.TryParse(workspace.LastIndexedAt, out var indexed) ? indexed.UtcDateTime.Ticks : null;
}
