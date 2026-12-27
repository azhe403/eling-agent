using System;
using System.Collections.Generic;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A held lease. The row stays when a newer snapshot arrives, so an open question or detail survives.</summary>
public sealed class ActiveLeaseRow : ReactiveObject
{
    private CommitLeaseDto _lease;
    private double _elapsedSeconds;
    private bool _isOpen;
    private bool _isReleaseAsked;

    public ActiveLeaseRow(CommitLeaseDto lease)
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

    // Counted from the backend's own numbers, because its clock may differ from this one.
    private double Age => _lease.AgeSeconds + _elapsedSeconds;
    private double Left => _lease.TtlSeconds - Age;

    public bool IsExpired => Left <= 0;
    public string LeftText => IsExpired ? "Expired" : $"{LeaseText.Duration(Left)} left";
    public string LeftColor => IsExpired ? "#f59e0b" : "#4ade80";

    public string TimesText
    {
        get
        {
            var heartbeat = Age - (_lease.LastHeartbeat - _lease.Since).TotalSeconds;
            return $"Held for {LeaseText.Duration(Age)} of {LeaseText.Duration(_lease.TtlSeconds)}, last sign of life {LeaseText.Duration(heartbeat)} ago";
        }
    }

    public string SinceText => $"Since {LeaseText.Moment(_lease.Since)}";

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
    public bool IsReleaseAsked { get => _isReleaseAsked; private set => this.RaiseAndSetIfChanged(ref _isReleaseAsked, value); }

    public void ToggleOpen() => IsOpen = !IsOpen;

    public void AskRelease() => IsReleaseAsked = true;

    public void KeepLease() => IsReleaseAsked = false;

    public void Update(CommitLeaseDto lease)
    {
        _lease = lease;
        _elapsedSeconds = 0;
        this.RaisePropertyChanged("");
    }

    public void Tick(double elapsedSeconds)
    {
        _elapsedSeconds = elapsedSeconds;
        this.RaisePropertyChanged(nameof(IsExpired));
        this.RaisePropertyChanged(nameof(LeftText));
        this.RaisePropertyChanged(nameof(LeftColor));
        this.RaisePropertyChanged(nameof(TimesText));
    }
}
