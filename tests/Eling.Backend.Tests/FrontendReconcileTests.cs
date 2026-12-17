using Eling.Backend.Bootstrap;

namespace Eling.Backend.Tests;

/// <summary>
/// Covers the reconcile decisions for the frontend dev server on port 4427.
/// </summary>
/// <remarks>
/// This logic is pure so it can be tested without spawning processes or binding
/// ports. What is under test is the policy: a healthy dashboard must never be
/// killed, and repeated failures must escalate so they cannot become a restart
/// loop.
/// </remarks>
public sealed class FrontendReconcileTests
{
    [Fact]
    public void Decide_WhenNothingListening_StartsFrontend()
    {
        var action = FrontendReconcile.Decide(
            portListening: false, responding: false, starting: false, consecutiveSilentProbes: 0);

        Assert.Equal(FrontendAction.Start, action);
    }

    [Fact]
    public void Decide_WhenListeningButNotResponding_RestartsFrontend()
    {
        // The full streak is what proves the hang: one slow on-demand compile
        // must not kill a working frontend, and a kill throws the compile
        // graph away.
        var action = FrontendReconcile.Decide(
            portListening: true, responding: false, starting: false,
            consecutiveSilentProbes: FrontendReconcile.SilentProbeThreshold);

        Assert.Equal(FrontendAction.Restart, action);
    }

    [Fact]
    public void Decide_WhenListeningButNotResponding_OnceOnly_LeavesFrontendAlone()
    {
        // A single silent probe is not proof of a hang - Next.js compiles
        // routes on demand, and the first hit can outlast the probe timeout.
        // Killing here is what made the loop thrash against its own spawn.
        var action = FrontendReconcile.Decide(
            portListening: true, responding: false, starting: false, consecutiveSilentProbes: 1);

        Assert.Equal(FrontendAction.None, action);
    }

    [Fact]
    public void Decide_WhenListeningButNotResponding_DuringStartupGrace_LeavesFrontendAlone()
    {
        // Next.js binds 4427 before it can answer, so a fresh spawn is
        // "listening but silent" for a while. Killing it there is what kept the
        // dashboard from ever coming up.
        var action = FrontendReconcile.Decide(
            portListening: true, responding: false, starting: true, consecutiveSilentProbes: 5);

        Assert.Equal(FrontendAction.None, action);
    }

    [Fact]
    public void Decide_WhenNothingListening_DuringStartupGrace_DoesNotSpawnAgain()
    {
        // A second pnpm would race the first one into EADDRINUSE.
        var action = FrontendReconcile.Decide(
            portListening: false, responding: false, starting: true, consecutiveSilentProbes: 0);

        Assert.Equal(FrontendAction.None, action);
    }

    [Fact]
    public void Decide_WhenHealthy_DuringStartupGrace_LeavesFrontendAlone()
    {
        var action = FrontendReconcile.Decide(
            portListening: true, responding: true, starting: true, consecutiveSilentProbes: 0);

        Assert.Equal(FrontendAction.None, action);
    }

    [Fact]
    public void Decide_WhenListeningAndResponding_LeavesFrontendAlone()
    {
        var action = FrontendReconcile.Decide(
            portListening: true, responding: true, starting: false, consecutiveSilentProbes: 0);

        Assert.Equal(FrontendAction.None, action);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 32)]
    [InlineData(6, 60)]
    [InlineData(50, 60)]
    public void RestartDelayAfter_EscalatesThenCapsAtSixtySeconds(int consecutiveFailures, int expectedSeconds)
    {
        var delay = FrontendReconcile.RestartDelayAfter(consecutiveFailures);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    [Fact]
    public void RestartDelayAfter_NoFailures_ReturnsZero()
    {
        var delay = FrontendReconcile.RestartDelayAfter(0);

        Assert.Equal(TimeSpan.Zero, delay);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("yes", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsWatchEnabled_ParsesTheEnvironmentFlagValue(string? raw, bool expected)
    {
        var enabled = FrontendReconcile.IsWatchEnabled(raw);

        Assert.Equal(expected, enabled);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    public void Decide_RestartsOnlyAfterTheFullSilentProbeStreak(
        int consecutiveSilentProbes,
        bool expectRestart)
    {
        // A silent probe can be a slow on-demand compile, and each kill costs
        // a full recompile, so the kill waits for the whole streak. The
        // threshold is what separates "still compiling" from "hung".
        var action = FrontendReconcile.Decide(
            portListening: true, responding: false, starting: false, consecutiveSilentProbes);

        Assert.Equal(expectRestart, action == FrontendAction.Restart);
    }

    [Fact]
    public void SilentProbeThreshold_MatchesTheRestartBoundary()
    {
        // The threshold and the policy have to agree: the first silent probe
        // at the threshold must already restart, and the one below it must not.
        var below = FrontendReconcile.Decide(
            portListening: true, responding: false, starting: false,
            consecutiveSilentProbes: FrontendReconcile.SilentProbeThreshold - 1);
        var at = FrontendReconcile.Decide(
            portListening: true, responding: false, starting: false,
            consecutiveSilentProbes: FrontendReconcile.SilentProbeThreshold);

        Assert.Equal(FrontendAction.None, below);
        Assert.Equal(FrontendAction.Restart, at);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("}")]
    [InlineData("[")]
    [InlineData("]")]
    [InlineData("at ignore-listed frames {")]
    [InlineData("    at Handler.method (file:1:2)")]
    public void IsNoisyStderrLine_DropsBlankAndStructuralLines(string? line)
    {
        // Next.js prints multi-line errors whose continuation lines carry no
        // information on their own. Forwarding each as WARN turned one HMR
        // failure into several log records.
        Assert.True(FrontendReconcile.IsNoisyStderrLine(line));
    }

    [Theory]
    [InlineData("[Server HMR] Update failed, re-evaluating modules: [Error: conflicting effects for the same key] {")]
    [InlineData("  code: 'GenericFailure'")]
    [InlineData("$ next dev -H 0.0.0.0 -p 4427")]
    [InlineData("Slow filesystem detected. The benchmark took 388ms.")]
    public void IsNoisyStderrLine_KeepsMeaningfulLines(string line)
    {
        Assert.False(FrontendReconcile.IsNoisyStderrLine(line));
    }

    [Fact]
    public void IsPortOwnerKillNeeded_WhenOwnKillFreedThePort_ReturnsFalse()
    {
        // After killing our own tree, 4427 is usually free. Running netstat
        // then only produces a spurious "no owner PID" warning on the happy
        // path - the holder already exited between probe and kill.
        Assert.False(FrontendReconcile.IsPortOwnerKillNeeded(portStillListening: false));
    }

    [Fact]
    public void IsPortOwnerKillNeeded_WhenPortStillBound_ReturnsTrue()
    {
        // A surviving holder is the case the netstat lookup exists for.
        Assert.True(FrontendReconcile.IsPortOwnerKillNeeded(portStillListening: true));
    }

    [Theory]
    [InlineData("backend", true)]
    [InlineData("BACKEND", true)]
    [InlineData("shell-job", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("garbage", false)]
    public void ResolveSpawner_Matrix(string? raw, bool expectBackend)
    {
        // The legacy path is opt-in: an unknown value must never select it by
        // accident, because the flag doubles as the revert switch.
        var spawner = FrontendReconcile.ResolveSpawner(raw);

        Assert.Equal(expectBackend, spawner == FrontendSpawner.Backend);
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(2, true, false)]
    [InlineData(3, false, false)]
    [InlineData(3, true, true)]
    [InlineData(5, true, true)]
    public void ShouldHardRestart_NeedsBothTheStreakAndTheWedgeSignal(int streak, bool wedged, bool expected)
    {
        // A 500 alone can be a compile error, which a restart cannot fix; the
        // Turbopack fatal in the job log is what proves the wedge.
        var restart = FrontendReconcile.ShouldHardRestart(streak, wedged);

        Assert.Equal(expected, restart);
    }

    [Theory]
    [InlineData(true, true, false, 1, false)]
    [InlineData(true, true, false, 2, true)]
    [InlineData(true, true, true, 5, false)]
    [InlineData(true, false, false, 5, false)]
    [InlineData(false, false, false, 5, false)]
    public void ShouldTakeOverUntrackedOwner_NeedsAnAnsweringPortNoLiveJobAndAStreak(
        bool listening, bool responding, bool homeAlive, int rounds, bool expected)
    {
        // Without a live tracked job the registry cannot prove who owns 4427;
        // two rounds keep a job handover from being mistaken for an orphan.
        var takeOver = FrontendReconcile.ShouldTakeOverUntrackedOwner(
            listening, responding, homeAlive, rounds);

        Assert.Equal(expected, takeOver);
    }
}
