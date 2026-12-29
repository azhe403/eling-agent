using System.Text;

namespace DevRelay;

/// <summary>
/// The lock that makes exactly one relay the supervisor of the dev backend.
/// </summary>
/// <remarks>FileShare.None is held for the life of the process, so the OS frees it when the relay dies and another relay can take over.</remarks>
internal sealed class DevRelayLeaderLock : IDisposable
{
    private readonly FileStream _stream;

    private DevRelayLeaderLock(FileStream stream) => _stream = stream;

    /// <summary>Returns the lock, or null while another live relay holds it.</summary>
    public static DevRelayLeaderLock? TryAcquire(string path)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }

        stream.SetLength(0);
        stream.Write(Encoding.UTF8.GetBytes(Environment.ProcessId.ToString()));
        stream.Flush();
        return new DevRelayLeaderLock(stream);
    }

    public void Dispose() => _stream.Dispose();
}
