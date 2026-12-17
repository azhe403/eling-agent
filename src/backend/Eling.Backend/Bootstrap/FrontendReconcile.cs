namespace Eling.Backend.Bootstrap;

/// <summary>
/// Reconcile policy for the frontend dev server: what to do with port 4427
/// given a probe result, and how long to wait before trying again after
/// repeated failures.
/// </summary>
/// <remarks>
/// Pure and side-effect free so it can be tested without spawning processes or
/// binding ports. State that changes between rounds - whether the port is
/// listening, whether the frontend has responded recently - belongs to the
/// loop, not to this class.
/// </remarks>
internal static class FrontendReconcile
{
    private const int BaseDelaySeconds = 2;
    private const int MaxDelaySeconds = 60;

    /// <summary>
    /// Backoff exponent cap. 2 * 2^6 = 128 already exceeds
    /// <see cref="MaxDelaySeconds"/>, so anything larger would clamp anyway.
    /// Capping the exponent also keeps the shift inside int range.
    /// </summary>
    private const int MaxExponent = 6;

    private const double MinJitterFactor = 0.5;
    private const double MaxJitterFactor = 1.5;

    /// <summary>
    /// A frontend that holds the port but does not answer is hung rather than
    /// not yet started, so it has to be killed before being respawned - unless
    /// the loop itself spawned it moments ago.
    /// </summary>
    /// <param name="starting">
    /// True while a spawn of our own is still inside its startup grace period.
    /// Next.js binds 4427 before it can answer anything and compiles routes on
    /// demand, so "listening but silent" is the expected startup shape. Without
    /// this the loop killed its own fresh spawn every few seconds and never let
    /// a dashboard come up.
    /// <para>
    /// Also true when the port is still silent: a second <c>pnpm</c> would race
    /// the first into EADDRINUSE, so a round inside the grace window decides
    /// nothing at all rather than spawning a competitor. No default here on
    /// purpose - every caller has to state which side of the grace window it
    /// is on.
    /// </para>
    /// </param>
    /// <param name="consecutiveSilentProbes">
    /// How many probe rounds in a row have found the port listening but silent.
    /// One slow compile must not be treated as a hang: Next.js compiles routes
    /// on demand, so a single silent probe is not proof of a hang. See
    /// <see cref="SilentProbeThreshold"/>.
    /// </param>
    public static FrontendAction Decide(
        bool portListening,
        bool responding,
        bool starting,
        int consecutiveSilentProbes) =>
        (portListening, responding) switch
        {
            (true, true) => FrontendAction.None,
            (true, false) when starting => FrontendAction.None,
            (true, false) when consecutiveSilentProbes < SilentProbeThreshold => FrontendAction.None,
            (true, false) => FrontendAction.Restart,
            _ when starting => FrontendAction.None,
            _ => FrontendAction.Start,
        };

    /// <summary>
    /// Consecutive silent probes required before a hung frontend is killed.
    /// One slow compile (&gt;10s first hit) must not be treated as a hang:
    /// Next.js compiles routes on demand, so a single silent probe is not
    /// proof of a hang. Every kill throws the in-memory graph away and makes
    /// the next route hit compile from scratch (a shell-jobs compile took
    /// ~24s), so the bar has to sit well above one slow route: four silent
    /// probes, each with the 10s probe timeout and a 5s re-probe gap (about
    /// a minute of continuous silence while the port stays held), is the
    /// evidence required before a kill.
    /// </summary>
    internal const int SilentProbeThreshold = 4;

    /// <summary>
    /// Wait before the next attempt. Doubles per consecutive failure and stops
    /// at <see cref="MaxDelaySeconds"/>, so a frontend that is genuinely broken
    /// (a compile error, say) cannot turn into a respawn storm that saturates
    /// the CPU.
    /// </summary>
    public static TimeSpan RestartDelayAfter(int consecutiveFailures)
    {
        if (consecutiveFailures <= 0)
            return TimeSpan.Zero;

        var exponent = Math.Min(consecutiveFailures - 1, MaxExponent);
        var seconds = Math.Min(BaseDelaySeconds * (1 << exponent), MaxDelaySeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Reads the ELING_WATCH_DASHBOARD environment variable as a boolean.
    /// </summary>
    /// <remarks>
    /// This variable has been set in the harness config file all along but no code ever
    /// read it. Without an explicit gate, every backend process running from
    /// inside the repo takes over port 4427 - including test processes, which
    /// then kill each other's frontend.
    /// </remarks>
    public static bool IsWatchEnabled(string? raw) =>
        raw is not null
        && (raw.Equals("1", StringComparison.Ordinal)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("yes", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads the ELING_DASHBOARD_SPAWNER environment variable.
    /// </summary>
    public static FrontendSpawner ResolveSpawner(string? raw) =>
        raw?.Trim().ToLowerInvariant() == "backend" ? FrontendSpawner.Backend : FrontendSpawner.ShellJob;

    /// <summary>
    /// Consecutive 5xx answers from the root probe before a wedged server is
    /// hard-restarted. One 500 can be an ordinary compile error, which a
    /// restart cannot fix; three in a row plus a Turbopack fatal in the job log
    /// is the wedge the probe cannot see by status alone.
    /// </summary>
    internal const int HardRestartAfterServerErrors = 3;

    /// <summary>
    /// Whether the loop should force a clean restart: the server answered 5xx
    /// for the whole streak AND its own log proves a Turbopack fatal. The log
    /// signal is required so a compile error never turns into a restart loop.
    /// </summary>
    public static bool ShouldHardRestart(int consecutiveServerErrors, bool wedged) =>
        wedged && consecutiveServerErrors >= HardRestartAfterServerErrors;

    /// <summary>
    /// Consecutive rounds a responding port may be owned by no live tracked job
    /// before the loop takes it over. Two rounds keep a job handover (old owner
    /// dying, replacement starting) from being mistaken for an orphan.
    /// </summary>
    internal const int UntrackedOwnerTakeoverAfterRounds = 2;

    /// <summary>
    /// Whether the loop should take over a port that answers but is not served
    /// by the job it tracks: an orphan whose registry row reconciled to Lost
    /// (wrapper pid died, node tree survived) or a server started by hand.
    /// </summary>
    public static bool ShouldTakeOverUntrackedOwner(
        bool portListening, bool responding, bool homeAlive, int consecutiveRounds) =>
        portListening && responding && !homeAlive && consecutiveRounds >= UntrackedOwnerTakeoverAfterRounds;

    /// <summary>
    /// Whether a dev-server stderr line carries no information on its own.
    /// </summary>
    /// <remarks>
    /// Next.js prints errors as a block: the message, a <c>code: '...'</c>
    /// detail line, a closing brace and sometimes stack-frame markers. Every
    /// line of that block was forwarded at WARN, so one HMR failure produced
    /// several records. Blank lines and bare delimiters are dropped too.
    /// </remarks>
    public static bool IsNoisyStderrLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return true;

        var trimmed = line.Trim();
        return trimmed is "{" or "}" or "[" or "]"
            || trimmed.StartsWith("at ", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a netstat owner lookup is still useful after the tree this
    /// backend spawned has been killed.
    /// </summary>
    /// <remarks>
    /// Killing our own tree is the planned path and normally releases 4427
    /// immediately. Querying port owners after that only finds nothing and
    /// logs a spurious warning about the happy path. The lookup is for the
    /// other case: a holder survived the kill and still owns the port.
    /// </remarks>
    public static bool IsPortOwnerKillNeeded(bool portStillListening) => portStillListening;

    /// <summary>
    /// Spreads a backoff delay over 0.5x to 1.5x so two loops that happen to be
    /// active at once do not wake on the same second.
    /// </summary>
    public static TimeSpan WithJitter(TimeSpan baseDelay)
    {
        var factor = MinJitterFactor + ((MaxJitterFactor - MinJitterFactor) * Random.Shared.NextDouble());
        return TimeSpan.FromMilliseconds(baseDelay.TotalMilliseconds * factor);
    }
}