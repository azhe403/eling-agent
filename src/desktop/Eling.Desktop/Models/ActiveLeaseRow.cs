using System.Collections.Generic;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A held lease. The row stays when a newer snapshot arrives, so its open details stay too.</summary>
public sealed class ActiveLeaseRow : LeaseRow
{
    private CommitLeaseDto _leaseDto;
    private double _elapsedSeconds;

    public ActiveLeaseRow(CommitLeaseDto lease)
    {
        _leaseDto = lease;
        Details =
        [
            new LeaseDetail("Lease ID", () => LeaseId),
            new LeaseDetail("Caller ID", () => CallerId),
            new LeaseDetail("Workspace", () => Checkout),
            new LeaseDetail("Branch", () => Branch),
            new LeaseDetail("Since", () => LeaseText.Moment(_leaseDto.Since)),
            new LeaseDetail("Last heartbeat", () => LeaseText.Moment(_leaseDto.LastHeartbeat)),
            new LeaseDetail("Lease age", () => LeaseText.Duration(Age)),
            new LeaseDetail("TTL", () => $"{LeaseText.Duration(Left)} remaining of {LeaseText.Duration(_leaseDto.TtlSeconds)}"),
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

    // Counted from the backend's own numbers, because its clock may differ from this one.
    private double Age => _leaseDto.AgeSeconds + _elapsedSeconds;
    private double Left => _leaseDto.TtlSeconds - Age;

    public bool IsExpired => Left <= 0;
    public string LeftText => IsExpired ? "0s · expired" : $"{LeaseText.Duration(Left)} left";
    public string TtlText => $"TTL {LeaseText.Duration(_leaseDto.TtlSeconds)}";
    public string AgeText => $"Age {LeaseText.Duration(Age)}";
    public string HeartbeatText => $"Heartbeat {LeaseText.Ago(Age - (_leaseDto.LastHeartbeat - _leaseDto.Since).TotalSeconds)}";

    public void Update(CommitLeaseDto lease)
    {
        _leaseDto = lease;
        _elapsedSeconds = 0;
        this.RaisePropertyChanged("");
        RefreshDetails();
    }

    public override void Tick(double elapsedSeconds)
    {
        _elapsedSeconds = elapsedSeconds;
        this.RaisePropertyChanged(nameof(IsExpired));
        this.RaisePropertyChanged(nameof(LeftText));
        this.RaisePropertyChanged(nameof(AgeText));
        this.RaisePropertyChanged(nameof(HeartbeatText));
        RefreshDetails();
    }
}
