using System.Globalization;
using Eling.Core.Database;
using Eling.Core.Shell;

namespace Eling.Backend.Shell;

/// <summary>
/// The order the job list is drawn in, following <c>docs/sorting-standard.md</c>:
/// the server orders the rows, an unknown key or direction falls back to the
/// default, and a missing value sits last in both directions. Equal readings
/// fall back to the command A to Z whichever way the column runs, so the order
/// never depends on registry order.
/// </summary>
public static class ShellJobSort
{
    public const string DefaultKey = "name";
    public const string NameKey = "name";
    public const string WorkspaceKey = "workspace";
    public const string StatusKey = "status";
    public const string StartedKey = "started";

    /// <summary>Reads a sort key off the wire; an unknown key is the default key, not an error.</summary>
    public static bool TryParseKey(string? value, out string key)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case NameKey:
                key = NameKey;
                return true;
            case WorkspaceKey:
                key = WorkspaceKey;
                return true;
            case StatusKey:
                key = StatusKey;
                return true;
            case StartedKey:
                key = StartedKey;
                return true;
            default:
                key = DefaultKey;
                return false;
        }
    }

    /// <summary>The folder a job ran in: the last segment of its working directory.</summary>
    public static string WorkspaceName(string workingDirectory)
    {
        var name = workingDirectory.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        return name is "." or ".." ? "" : name;
    }

    /// <summary>A new list; the caller's list is never reordered.</summary>
    public static IReadOnlyList<ShellJobRecord> Apply(IReadOnlyList<ShellJobRecord> rows, string key, SortOrder order)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var resolved = TryParseKey(key, out var known) ? known : DefaultKey;
        var result = new List<ShellJobRecord>(rows);
        result.Sort((left, right) => Compare(left, right, resolved, order));
        return result;
    }

    private static int Compare(ShellJobRecord left, ShellJobRecord right, string key, SortOrder order)
    {
        var primary = CompareColumn(left, right, key, order);
        if (primary != 0)
        {
            return primary;
        }

        var byName = CompareText(left.Command, right.Command);
        if (byName != 0)
        {
            return byName;
        }

        var byWorkspace = CompareText(WorkspaceName(left.WorkingDirectory), WorkspaceName(right.WorkingDirectory));
        return byWorkspace != 0 ? byWorkspace : string.CompareOrdinal(left.Id, right.Id);
    }

    private static int CompareColumn(ShellJobRecord left, ShellJobRecord right, string key, SortOrder order)
    {
        var sign = order == SortOrder.Descending ? -1 : 1;
        switch (key)
        {
            case WorkspaceKey:
            {
                var l = WorkspaceName(left.WorkingDirectory);
                var r = WorkspaceName(right.WorkingDirectory);

                // No workspace is unknown, not "A": it never claims the top.
                if (l.Length == 0 && r.Length == 0) return 0;
                if (l.Length == 0) return 1;
                if (r.Length == 0) return -1;
                return sign * CompareText(l, r);
            }

            case StatusKey:
                return sign * Rank(left.Status).CompareTo(Rank(right.Status));

            case StartedKey:
                // Ascending is the natural reading of a date: newest first.
                return sign * right.StartedAt.CompareTo(left.StartedAt);

            default:
                return sign * CompareText(left.Command, right.Command);
        }
    }

    private static int Rank(ShellJobStatus status) => status switch
    {
        ShellJobStatus.Running => 0,
        ShellJobStatus.Exited => 1,
        ShellJobStatus.Stopped => 2,
        _ => 3
    };

    /// <summary>Case does not matter and a number in the text reads as a number.</summary>
    private static int CompareText(string left, string right)
        => string.Compare(left, right, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
}
