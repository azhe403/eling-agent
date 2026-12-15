namespace Eling.Core.Shell;

/// <summary>
/// When a shell job is started again without a person asking, following the
/// Docker restart-policy names. <c>Off</c> is the default: nothing runs a job
/// but an explicit start.
/// </summary>
public enum ShellJobRestartPolicy
{
    /// <summary>Never start or restart automatically.</summary>
    Off,

    /// <summary>Start when Eling starts, and restart after every exit, even if it was stopped by hand before.</summary>
    Always,

    /// <summary>Like Always, but a job stopped by hand stays stopped, also across an Eling restart.</summary>
    UnlessStopped,

    /// <summary>Restart only after a non-zero or unknown exit; never started at Eling startup.</summary>
    OnFailure
}
