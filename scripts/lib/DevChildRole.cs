namespace DevRelay;

/// <summary>
/// What a relay's backend child may do, decided by whether the relay holds the leader lock.
/// </summary>
/// <remarks>Only the leader's child binds 4417 and runs the 4427 dev server. Followers keep MCP clients working on a private port. Pure so it can be tested.</remarks>
internal static class DevChildRole
{
    /// <summary>The dashboard port: 4417 (or the configured one) for the leader; null for a follower, which takes a free port.</summary>
    public static string? DashboardPort(bool leader, string? configured) =>
        leader ? configured ?? "4417" : null;

    /// <summary>The dev-server switch: on for the leader only, so one dev server runs on 4427.</summary>
    public static string WatchDashboard(bool leader, string? configured) =>
        leader ? configured ?? "1" : "0";

    /// <summary>True when the child must be replaced: it runs another build, or its role changed.</summary>
    public static bool NeedsReplacement(string currentSlot, string? newestSlot, bool childIsLeader, bool isLeader) =>
        newestSlot != null && (newestSlot != currentSlot || childIsLeader != isLeader);
}
