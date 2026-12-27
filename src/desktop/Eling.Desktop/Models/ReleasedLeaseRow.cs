using System;
using System.Collections.Generic;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A lease that ended. Only how long ago that was still changes.</summary>
public sealed class ReleasedLeaseRow : LeaseRow
{
    private readonly ReleasedLeaseDto _leaseDto;

    public ReleasedLeaseRow(ReleasedLeaseDto lease)
    {
        _leaseDto = lease;
        Details =
        [
            new LeaseDetail("Lease ID", () => LeaseId),
            new LeaseDetail("Caller ID", () => CallerId),
            new LeaseDetail("Workspace", () => Checkout),
            new LeaseDetail("Branch", () => Branch),
            new LeaseDetail("Since", () => LeaseText.Moment(_leaseDto.Since)),
            new LeaseDetail("Released at", () => _leaseDto.ReleasedAt is { } released ? LeaseText.Moment(released) : "—"),
            new LeaseDetail("Release reason", () => Reason),
            new LeaseDetail("Description", () => Description)
        ];
    }

    public override string LeaseId => _leaseDto.LeaseId;
    public override string CallerId => _leaseDto.CallerId;
    public override string Checkout => _leaseDto.Checkout;
    public override string Branch => _leaseDto.Branch ?? "—";
    public override string Description => _leaseDto.Description is { Length: > 0 } text ? text : "—";
    public override string SinceText => $"Since {LeaseText.Moment(_leaseDto.Since)}";
    public override IReadOnlyList<string> Paths => _leaseDto.Paths ?? [];
    public override IReadOnlyList<LeaseDetail> Details { get; }

    public string Reason => _leaseDto.Reason ?? "—";
    public bool IsForced => _leaseDto.Reason == "forced";
    public bool IsHeldKnown => _leaseDto.ReleasedAt is not null;
    public string HeldText => _leaseDto.ReleasedAt is { } released ? $"Held {LeaseText.Duration((released - _leaseDto.Since).TotalSeconds)}" : "";

    public string ReleasedText => _leaseDto.ReleasedAt is { } released
        ? $"Released {LeaseText.Moment(released)} ({LeaseText.Ago((DateTimeOffset.Now - released).TotalSeconds)})"
        : "Released —";

    public override void Tick(double elapsedSeconds) => this.RaisePropertyChanged(nameof(ReleasedText));
}
