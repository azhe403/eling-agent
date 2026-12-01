using System.Text;

namespace Eling.Backend.Shell;

/// <summary>
/// Reads a job log that the writing shell may still hold open. Every read works
/// against the length the file had when it was opened, so a fast writer cannot
/// keep a call running. Offsets are byte positions in the file.
/// </summary>
internal static class ShellJobLogReader
{
    private const int ChunkSize = 65_536;

    private sealed record ShellLogLine(
        string Text,
        long End,
        bool Complete);

    public static ShellJobLogRead Read(
        string path, int tail, int maxBytes, string? contains, long? sinceOffset, bool running)
    {
        if (sinceOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sinceOffset), "sinceOffset cannot be negative.");
        }

        if (!File.Exists(path))
        {
            return new ShellJobLogRead([], false, sinceOffset ?? 0);
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(stream, tail, maxBytes, contains, sinceOffset, running, beforeBackwardScan: null);
    }

    /// <summary>
    /// Reads from an already-open log. The length is snapshotted here; the file
    /// may shrink afterwards. <paramref name="beforeBackwardScan"/> runs after the
    /// tail bytes are read and before the backward search for a line break, so a
    /// test can truncate the file inside that window.
    /// </summary>
    internal static ShellJobLogRead Read(
        FileStream stream, int tail, int maxBytes, string? contains, long? sinceOffset, bool running,
        Action? beforeBackwardScan)
    {
        if (sinceOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sinceOffset), "sinceOffset cannot be negative.");
        }

        var length = stream.Length;
        if (sinceOffset > length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sinceOffset), $"sinceOffset is past the end of the log ({length} bytes).");
        }

        var needle = string.IsNullOrEmpty(contains) ? null : contains;
        if (sinceOffset is { } start)
        {
            return ReadForward(stream, start, length, tail, maxBytes, needle, running);
        }

        return needle is null
            ? ReadEnd(stream, length, tail, maxBytes, beforeBackwardScan)
            : SearchAll(stream, length, tail, maxBytes, needle, running);
    }

    /// <summary>
    /// The last lines, read from a byte window so the whole file is never loaded.
    /// A first line the window cuts through is dropped rather than shown mangled.
    /// </summary>
    private static ShellJobLogRead ReadEnd(
        FileStream stream, long length, int tail, int maxBytes, Action? beforeBackwardScan)
    {
        var skip = Math.Max(0, length - maxBytes);
        var buffer = new byte[(int)(length - skip)];
        stream.Position = skip;
        var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);

        using var reader = new StreamReader(new MemoryStream(buffer, 0, count));
        var lines = reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (skip > 0 && lines.Length > 0)
        {
            lines = lines[1..];
        }

        var selected = new List<string>();
        var bytes = 0;
        var truncated = lines.Length > tail;
        for (var i = lines.Length - 1; i >= 0 && selected.Count < tail; i--)
        {
            var lineBytes = Encoding.UTF8.GetByteCount(lines[i]) + 1;
            if (bytes + lineBytes > maxBytes)
            {
                truncated = true;
                break;
            }

            selected.Add(lines[i]);
            bytes += lineBytes;
        }

        selected.Reverse();
        beforeBackwardScan?.Invoke();
        return new ShellJobLogRead([.. selected], truncated, EndOfLastCompleteLine(stream, length));
    }

    private static ShellJobLogRead ReadForward(
        FileStream stream, long start, long length, int tail, int maxBytes, string? needle, bool running)
    {
        var selected = new List<string>();
        var bytes = 0;
        var consumed = start;

        foreach (var row in Lines(stream, start, length))
        {
            if (!row.Complete && running)
            {
                break;
            }

            if (row.Text.Length > 0 && Matches(row.Text, needle))
            {
                var lineBytes = Encoding.UTF8.GetByteCount(row.Text) + 1;
                var fits = selected.Count < tail && bytes + lineBytes <= maxBytes;
                if (!fits && selected.Count > 0)
                {
                    return new ShellJobLogRead([.. selected], true, consumed);
                }

                // A line too long on its own is cut and consumed whole, so the
                // cursor always moves.
                var line = Cut(row.Text, maxBytes - 1);
                selected.Add(line);
                bytes += Encoding.UTF8.GetByteCount(line) + 1;
            }

            consumed = row.End;
        }

        return new ShellJobLogRead([.. selected], false, consumed);
    }

    private static ShellJobLogRead SearchAll(
        FileStream stream, long length, int tail, int maxBytes, string needle, bool running)
    {
        var matches = new Queue<string>();
        var bytes = 0;
        var truncated = false;
        long consumed = 0;

        foreach (var row in Lines(stream, 0, length))
        {
            if (!row.Complete && running)
            {
                break;
            }

            consumed = row.End;
            if (row.Text.Length == 0 || !Matches(row.Text, needle))
            {
                continue;
            }

            var line = Cut(row.Text, maxBytes - 1);
            matches.Enqueue(line);
            bytes += Encoding.UTF8.GetByteCount(line) + 1;
            while (matches.Count > tail || bytes > maxBytes)
            {
                bytes -= Encoding.UTF8.GetByteCount(matches.Dequeue()) + 1;
                truncated = true;
            }
        }

        return new ShellJobLogRead([.. matches], truncated, consumed);
    }

    /// <summary>
    /// Lines between two byte positions. '\r' and '\n' each end a line, so CRLF
    /// yields an extra empty line that callers consume but never return. End is
    /// the position just past the line, including its line break.
    /// </summary>
    private static IEnumerable<ShellLogLine> Lines(
        FileStream stream, long start, long length)
    {
        var chunk = new byte[ChunkSize];
        var pending = new MemoryStream();
        var lineStart = start;
        var position = start;
        stream.Position = start;

        while (position < length)
        {
            var read = stream.Read(chunk, 0, (int)Math.Min(ChunkSize, length - position));
            if (read == 0)
            {
                break;
            }

            var from = 0;
            for (var i = 0; i < read; i++)
            {
                if (chunk[i] is not ((byte)'\n' or (byte)'\r'))
                {
                    continue;
                }

                pending.Write(chunk, from, i - from);
                var end = position + i + 1;
                yield return new ShellLogLine(Decode(pending, lineStart), end, true);
                pending.SetLength(0);
                lineStart = end;
                from = i + 1;
            }

            pending.Write(chunk, from, read - from);
            position += read;
        }

        if (pending.Length > 0)
        {
            yield return new ShellLogLine(Decode(pending, lineStart), position, false);
        }
    }

    private static string Decode(MemoryStream line, long lineStart)
    {
        var bytes = line.GetBuffer().AsSpan(0, (int)line.Length);
        if (lineStart == 0 && bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            bytes = bytes[Encoding.UTF8.Preamble.Length..];
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private static bool Matches(string text, string? needle)
        => needle is null || text.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static string Cut(string text, int limit)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= limit)
        {
            return text;
        }

        var end = limit;
        while (end > 0 && (bytes[end] & 0xC0) == 0x80)
        {
            end--;
        }

        return Encoding.UTF8.GetString(bytes, 0, end);
    }

    /// <summary>
    /// Scans backwards from <paramref name="length"/> for the last line break.
    /// The writer may truncate the file after the snapshot, so each read keeps only
    /// the bytes that were actually returned and the scan resumes from the file's
    /// current length when it is shorter than the position it wanted. The scan end
    /// strictly decreases on every pass, so the loop always terminates.
    /// </summary>
    private static long EndOfLastCompleteLine(FileStream stream, long length)
    {
        var chunk = new byte[4_096];
        var end = length;
        while (end > 0)
        {
            var size = (int)Math.Min(chunk.Length, end);
            var position = end - size;
            stream.Position = position;
            var read = stream.ReadAtLeast(chunk, size, throwOnEndOfStream: false);
            for (var i = read - 1; i >= 0; i--)
            {
                if (chunk[i] is (byte)'\n' or (byte)'\r')
                {
                    return position + i + 1;
                }
            }

            end = Math.Min(position, stream.Length);
        }

        return 0;
    }
}
