namespace Eling.Backend.Dtos;

/// <summary>
/// One port's state at the end of a <c>port_wait</c> call.
/// </summary>
/// <param name="Port">The probed port.</param>
/// <param name="Ready">
/// True once a loopback connection was accepted (and, when a health path was
/// given, that path answered 2xx).
/// </param>
/// <param name="ReadyAfterMs">
/// Milliseconds from the call start to the first observed ready state, or
/// null when the port never became ready.
/// </param>
/// <param name="LastError">
/// The last observed failure for a port that never became ready; null
/// otherwise.
/// </param>
public sealed record PortWaitEntry(
    int Port,
    bool Ready,
    long? ReadyAfterMs,
    string? LastError);

/// <summary>
/// Result of a <c>port_wait</c> call. A timeout is a normal result with
/// <see cref="Satisfied"/> false, not an exception.
/// </summary>
/// <param name="Satisfied">True when the requested all/any condition was met before the timeout.</param>
/// <param name="Mode">The normalized mode: <c>all</c> or <c>any</c>.</param>
/// <param name="TimeoutMs">The effective timeout after clamping.</param>
/// <param name="ElapsedMs">Total time spent waiting.</param>
/// <param name="Ports">One entry per distinct requested port, in input order.</param>
public sealed record PortWaitResult(
    bool Satisfied,
    string Mode,
    int TimeoutMs,
    long ElapsedMs,
    IReadOnlyList<PortWaitEntry> Ports);
