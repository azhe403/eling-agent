using System.Collections.Generic;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A lease that ended. Nothing in it changes any more.</summary>
public sealed class ReleasedLeaseRow : ReactiveObject
{
    private readonly ReleasedLeaseDto _lease;
    private bool _isOpen;

    public ReleasedLeaseRow(ReleasedLeaseDto lease)
    {
        _lease = lease;
    }

    public string LeaseId => _lease.LeaseId;
    public string CallerId => _lease.CallerId;
    public string Checkout => _lease.Checkout;
    public string Workspace => LeaseText.WorkspaceName(Checkout);
    public string Branch => _lease.Branch ?? "—";
    public string Description => _lease.Description is { Length: > 0 } text ? text : "No description";
    public IReadOnlyList<string> Paths => _lease.Paths ?? [];
    public bool HasPaths => Paths.Count > 0;
    public string Reason => _lease.Reason ?? "ended";
    public string ReasonColor => _lease.Reason == "forced" ? "#f87171" : "#9ca3af";
    public string SinceText => $"Since {LeaseText.Moment(_lease.Since)}";

    public string TimesText => _lease.ReleasedAt is { } released
        ? $"Released {LeaseText.Moment(released)}, held for {LeaseText.Duration((released - _lease.Since).TotalSeconds)}"
        : "Released";

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isOpen, value);
            this.RaisePropertyChanged(nameof(OpenText));
        }
    }

    public string OpenText => IsOpen ? "Hide details" : "Details";

    public void ToggleOpen() => IsOpen = !IsOpen;
}
