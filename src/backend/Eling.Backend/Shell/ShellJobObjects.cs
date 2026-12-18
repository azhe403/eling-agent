using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Eling.Backend.Shell;

/// <summary>
/// One Windows job object per launched shell job: every descendant stays in
/// the job, so stop and restart terminate the whole tree in one call instead of
/// walking parent-child links and racing children spawned during the walk.
/// </summary>
/// <remarks>
/// Deliberately no KILL_ON_JOB_CLOSE limit: a job must outlive the backend that
/// launched it, exactly like the process itself. The handle is owned by this
/// process, so after a backend restart the job object is gone and the routes
/// fall back to the best-effort tree kill.
/// </remarks>
public static class ShellJobObjects
{
    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessTerminate = 0x0001;

    private static readonly ConcurrentDictionary<string, IntPtr> Jobs = new(StringComparer.Ordinal);

    /// <summary>
    /// Puts a freshly launched process (and therefore its future children)
    /// into a new job. Returns false when the OS refuses; the caller then keeps
    /// the tree-kill path.
    /// </summary>
    public static bool TryAttach(string id, int pid)
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return false;
        }

        var process = OpenProcess(ProcessSetQuota | ProcessTerminate, false, pid);
        if (process == IntPtr.Zero)
        {
            CloseHandle(job);
            return false;
        }

        try
        {
            if (!AssignProcessToJobObject(job, process))
            {
                CloseHandle(job);
                return false;
            }

            // A supervisor restart reuses the id; the old handle is dead then.
            Jobs.AddOrUpdate(
                id,
                job,
                (_, previous) =>
                {
                    CloseHandle(previous);
                    return job;
                });
            return true;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>
    /// Terminates every process in the job and releases it. False when this
    /// process holds no job for the id (another backend generation launched it).
    /// </summary>
    public static bool TryTerminate(string id)
    {
        if (!Jobs.TryRemove(id, out var job))
        {
            return false;
        }

        try
        {
            return TerminateJobObject(job, 1);
        }
        finally
        {
            CloseHandle(job);
        }
    }

    /// <summary>Drops the handle without touching the processes (a forgotten job).</summary>
    public static void Release(string id)
    {
        if (Jobs.TryRemove(id, out var job))
        {
            CloseHandle(job);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
}
