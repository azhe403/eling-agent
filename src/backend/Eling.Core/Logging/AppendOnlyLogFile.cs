using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Eling.Core.Logging;

/// <summary>
/// A log file several processes append to at the same time.
/// </summary>
/// <remarks>
/// <see cref="FileMode.Append"/> only seeks to the end once, when the file is
/// opened; from then on the stream writes at a position of its own. Two processes
/// sharing a file therefore overwrite each other's lines, and one that keeps
/// writing after another truncated the file leaves a hole of NUL bytes. On Unix
/// the file is opened with <c>O_APPEND</c>, so the kernel puts every write at the
/// current end. Elsewhere the end is looked up before each write, which leaves
/// only the instant between the two calls.
/// </remarks>
internal sealed class AppendOnlyLogFile : IDisposable
{
    private const int WriteOnly = 0x1;
    private const int InterruptedError = 4;

    // The flag values differ between Linux and the BSD-derived macOS.
    private static readonly int AppendFlag = OperatingSystem.IsLinux() ? 0x400 : 0x8;
    private static readonly int CloseOnExecFlag = OperatingSystem.IsLinux() ? 0x80000 : 0x1000000;

    private readonly SafeFileHandle? _safeHandle;
    private readonly FileStream? _fileStream;

    public AppendOnlyLogFile(string path)
    {
        // FileShare.Delete is what lets another Eling process archive or
        // rotate this file while it is still open here. Without it the
        // handle blocks Move and Delete outright on Windows, which is how
        // a format switch (or a rollover) leaves a large active file that
        // belongs to no archive and is therefore never pruned.
        var stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 0);

        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            _fileStream = stream;
            return;
        }

        // The stream above created the file, so open() needs no mode argument.
        stream.Dispose();
        var descriptor = OpenFile(path, WriteOnly | AppendFlag | CloseOnExecFlag);
        if (descriptor < 0)
        {
            throw LastError($"Could not open '{path}' for appending");
        }

        _safeHandle = new SafeFileHandle(descriptor, ownsHandle: true);
    }

    /// <summary>Adds the bytes at the current end of the file, in one write.</summary>
    public void Append(byte[] bytes)
    {
        if (_fileStream != null)
        {
            _fileStream.Seek(0, SeekOrigin.End);
            _fileStream.Write(bytes);
            return;
        }

        var remaining = bytes;
        while (remaining.Length > 0)
        {
            var written = WriteFile(_safeHandle!, remaining, (nuint)remaining.Length);
            if (written < 0)
            {
                if (Marshal.GetLastPInvokeError() == InterruptedError) continue;
                throw LastError("Could not append to the log file");
            }

            // Short writes are rare (a full disk); normally this ends the loop.
            remaining = remaining[(int)written..];
        }
    }

    public void Dispose()
    {
        _safeHandle?.Dispose();
        _fileStream?.Dispose();
    }

    private static IOException LastError(string message)
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException($"{message}: {error.Message}", error);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern nint WriteFile(SafeFileHandle file, byte[] buffer, nuint count);
}
