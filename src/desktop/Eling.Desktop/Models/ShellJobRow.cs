using System;
using System.Linq;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// A shell job row with the display facts the dashboard card shows: the
/// status tone, the tag and auto-start badges, and the pid/start line.
/// </summary>
public sealed class ShellJobRow : ReactiveObject
{
    private ShellJobRecordDto _record;

    public ShellJobRow(ShellJobRecordDto record) => _record = record;

    public ShellJobRecordDto Record => _record;

    public string Id => _record.Id;
    public string Command => _record.Command;
    public string Status => _record.Status;
    public string? Tag => _record.Tag;
    public string RestartPolicy => _record.RestartPolicy;
    public bool IsRunning => string.Equals(_record.Status, "Running", StringComparison.Ordinal);

    public bool HasTag => !string.IsNullOrWhiteSpace(Tag);

    /// <summary>Running is the only healthy state; a lost job needs attention.</summary>
    public string StatusColor => _record.Status switch
    {
        "Running" => "#34d399",
        "Lost" => "#ef4444",
        _ => "#9ca3af"
    };

    /// <summary>The dashboard badge rule: shown only when a policy is set.</summary>
    public bool HasPolicyBadge => !string.Equals(RestartPolicy, "Off", StringComparison.Ordinal);

    public string PolicyLabel => PolicyOptions.FirstOrDefault(option => option.Value == RestartPolicy)?.Label ?? RestartPolicy;

    public string PolicyBadge => $"↻ {PolicyLabel}";

    public string PolicyTooltip => $"Auto start: {PolicyLabel}";

    /// <summary>What the list search matches, lower-cased once per row.</summary>
    public string SearchText =>
        $"{_record.Command} {_record.Pid} {_record.Status} {_record.Tag} {_record.WorkingDirectory}".ToLowerInvariant();

    /// <summary>The last folder of the working directory, as the dashboard shows it.</summary>
    public string Workspace
    {
        get
        {
            var name = _record.WorkingDirectory
                .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault() ?? "";
            return name is "." or ".." ? "" : name;
        }
    }

    public string WorkspaceTooltip => _record.WorkingDirectory;

    public string PidText => _record.Pid > 0 ? _record.Pid.ToString() : "—";

    /// <summary>Compact for the facts line; <see cref="StartedTooltip"/> carries the full stamp.</summary>
    public string StartedText => _record.StartedAt.ToLocalTime().ToString("MM-dd HH:mm");

    public string StartedTooltip => _record.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>
    /// The dropdown's options in server-enum order. Static because they are
    /// the same for every row and every instance.
    /// </summary>
    public static ShellJobPolicyOption[] PolicyOptions { get; } =
    [
        new("Off", "Off"),
        new("Always", "Always"),
        new("UnlessStopped", "Unless stopped"),
        new("OnFailure", "On failure")
    ];

    /// <summary>Replaces the record after a policy change, stop or restart, and repaints the row.</summary>
    public void Apply(ShellJobRecordDto record)
    {
        _record = record;
        this.RaisePropertyChanged(nameof(Record));
        this.RaisePropertyChanged(nameof(Status));
        this.RaisePropertyChanged(nameof(IsRunning));
        this.RaisePropertyChanged(nameof(Tag));
        this.RaisePropertyChanged(nameof(HasTag));
        this.RaisePropertyChanged(nameof(RestartPolicy));
        this.RaisePropertyChanged(nameof(HasPolicyBadge));
        this.RaisePropertyChanged(nameof(PolicyLabel));
        this.RaisePropertyChanged(nameof(PolicyBadge));
        this.RaisePropertyChanged(nameof(PolicyTooltip));
        this.RaisePropertyChanged(nameof(StatusColor));
        this.RaisePropertyChanged(nameof(Workspace));
        this.RaisePropertyChanged(nameof(WorkspaceTooltip));
        this.RaisePropertyChanged(nameof(PidText));
        this.RaisePropertyChanged(nameof(StartedText));
        this.RaisePropertyChanged(nameof(StartedTooltip));
        this.RaisePropertyChanged(nameof(SearchText));
    }
}
