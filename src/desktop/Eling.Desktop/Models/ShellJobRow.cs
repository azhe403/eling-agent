using System;
using System.Linq;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One restart-policy choice in the Shell Jobs dropdown.</summary>
public sealed class ShellJobPolicyOption
{
    public ShellJobPolicyOption(string value, string label)
    {
        Value = value;
        Label = label;
    }

    /// <summary>The server enum name (Off, Always, UnlessStopped, OnFailure).</summary>
    public string Value { get; }

    /// <summary>The Docker-style label the dashboard shows.</summary>
    public string Label { get; }

    public override string ToString() => Label;
}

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

    public string MetaText
    {
        get
        {
            var started = _record.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var pid = _record.Pid > 0 ? _record.Pid.ToString() : "—";
            return $"PID {pid} · {started}";
        }
    }

    /// <summary>What the list search matches, lower-cased once per row.</summary>
    public string SearchText =>
        $"{_record.Command} {_record.Pid} {_record.Status} {_record.Tag} {_record.WorkingDirectory}".ToLowerInvariant();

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
        this.RaisePropertyChanged(nameof(MetaText));
        this.RaisePropertyChanged(nameof(SearchText));
    }
}
