namespace Eling.Backend.Bootstrap;

/// <summary>
/// The machine-wide lease a backend holds while it owns one dashboard port.
/// <see cref="ProcessStartTicks"/> guards against PID reuse, and
/// <see cref="LastHeartbeat"/> drives the TTL and hard-grace liveness rules.
/// </summary>
public sealed record DashboardOwnerLease(
    string LeaseId,
    int Port,
    int ProcessId,
    long ProcessStartTicks,
    DateTimeOffset Since,
    DateTimeOffset LastHeartbeat,
    int TtlSeconds);
