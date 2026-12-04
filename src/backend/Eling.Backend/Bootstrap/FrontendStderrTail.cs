using System.Threading;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Keeps the last meaningful stderr line from one dev-server spawn.
/// </summary>
/// <remarks>
/// The supervisor forwards stderr at DEBUG so raw output is retained without
/// flooding WARN. When the process exits, one warning with this single line
/// is enough to say why - the old behaviour emitted a warning per line and
/// buried the useful message among braces and stack-frame markers.
/// </remarks>
internal sealed class FrontendStderrTail
{
    private string? _last;

    /// <summary>The most recent non-noise line, or null when there was none.</summary>
    public string? Last => Volatile.Read(ref _last);

    /// <summary>Ignores structural lines; remembers a real one for the exit report.</summary>
    public void Record(string? line)
    {
        if (FrontendReconcile.IsNoisyStderrLine(line)) return;
        Volatile.Write(ref _last, line);
    }
}
