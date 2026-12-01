# Shell Job Log Search and Incremental Read Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `shell_job_log` can search a job's whole log and read only the lines written since the previous call.

**Architecture:** A new static reader, `ShellJobLogReader`, owns all log-file reading. `ShellJobStore.ReadTail` keeps the registry lookup and delegates to it. The MCP tool passes two new optional parameters through.

**Tech Stack:** C# / .NET 10, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-01-shell-job-log-search-design.md`

## Execution notes

- Implementers run on `claude-agent/haiku`. An implementer may have no shell: if so, it edits files only and reports which "Run" steps it could not run. The controller runs them and sends failures back.
- **Do not commit, stage, stash or reset.** The checkout holds other uncommitted work. Leave every change in the working tree.
- Touch only the files listed in your task.
- A dev backend is running. Never stop it. Run tests with a separate output root, from the repo root, in PowerShell:
  `$env:ELING_OUTPUT_ROOT=".bin-test"; dotnet test tests/Eling.Backend.Tests --artifacts-path .bin-test --filter "FullyQualifiedName~ShellJob"`

## Global Constraints

- All code, comments and test data are in English.
- `contains` is a case-insensitive literal substring (`StringComparison.OrdinalIgnoreCase`), not trimmed; null or empty means no filter.
- `tail` is clamped to `[1, 2000]`, `maxBytes` to `[1024, 1048576]`, in every mode.
- Calls without the new parameters keep their current lines and `truncated` value.
- Offsets are byte positions in the log file.
- No dashboard change, no new MCP tool, no new REST query parameter.

## Review Focus

1. A line still being written while the job runs must not be returned in pieces or skipped by an incremental read (Task 1).
2. Paging a CRLF log with `nextOffset` must visit every line once and end with `truncated: false`, not loop on a leftover `\n` (Task 1).
3. Lines that cross the reader's 64 KiB chunk boundary must come back whole (Task 1).
4. An over-long non-ASCII line must be cut without a broken character and must advance the cursor (Task 1).
5. The log must stay readable while the job's shell holds it open for writing (Task 1).

---

### Task 1: Log reader, result field, and store

**Files:**
- Create: `src/backend/Eling.Backend/Shell/ShellJobLogReader.cs`
- Create: `tests/Eling.Backend.Tests/Shell/ShellJobLogReaderTests.cs`
- Modify: `src/backend/Eling.Core/Shell/ShellJobLogTail.cs`
- Modify: `src/backend/Eling.Backend/Shell/ShellJobStore.cs` (`ReadTail`, `ReadTailRecord`, `ReadLinesShared`)

**Interfaces:**
- Produces: `ShellJobLogTail(string JobId, ShellJobStatus Status, string[] Lines, bool Truncated, long NextOffset)`
- Produces: `ShellJobStore.ReadTail(string id, int tail, int maxBytes, string? contains = null, long? sinceOffset = null)`; throws `KeyNotFoundException` for an unknown job and `ArgumentOutOfRangeException` for a bad offset.
- Produces: `ShellJobLogReader.Read(string path, int tail, int maxBytes, string? contains, long? sinceOffset, bool running)`. The caller has already clamped `tail` and `maxBytes`.

- [ ] **Step 1: Write the failing tests** in `ShellJobLogReaderTests.cs`:

```csharp
using System.Text;
using Eling.Backend.Shell;
using Xunit;

namespace Eling.Backend.Tests.Shell;

public sealed class ShellJobLogReaderTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"eling-joblog-{Guid.NewGuid():N}.log");

    private void Write(string text) => File.WriteAllBytes(_path, Encoding.UTF8.GetBytes(text));

    private ShellJobLogRead Read(
        string? contains = null, long? since = null, int tail = 200, int maxBytes = 65_536, bool running = false)
        => ShellJobLogReader.Read(_path, tail, maxBytes, contains, since, running);

    [Fact]
    public void Tail_ReturnsLastLinesAndEndOffset()
    {
        Write("one\ntwo\nthree\n");

        var read = Read(tail: 2);

        Assert.Equal(["two", "three"], read.Lines);
        Assert.True(read.Truncated);
        Assert.Equal(14, read.NextOffset);
    }

    [Fact]
    public void Tail_ShowsUnfinishedLineButLeavesOffsetBeforeIt()
    {
        Write("one\ntw");

        var read = Read(running: true);

        Assert.Equal(["one", "tw"], read.Lines);
        Assert.Equal(4, read.NextOffset);
    }

    [Fact]
    public void Tail_OffsetIsFoundWhenTheLastLineBreakIsBeforeTheByteWindow()
    {
        Write("one\n" + new string('x', 10_000));

        Assert.Equal(4, Read(maxBytes: 1_024).NextOffset);
    }

    [Fact]
    public void Search_FindsEarlyLineOutsideTheTailWindow()
    {
        var text = new StringBuilder("Boom: ERROR at start\n");
        for (var i = 0; i < 20_000; i++)
        {
            text.Append("noise ").Append(i).Append('\n');
        }
        Write(text.ToString());

        var read = Read(contains: "error", tail: 5, maxBytes: 1_024);

        Assert.Equal(["Boom: ERROR at start"], read.Lines);
        Assert.False(read.Truncated);
        Assert.Equal(new FileInfo(_path).Length, read.NextOffset);
    }

    [Fact]
    public void Search_KeepsTheLastMatches()
    {
        Write("hit 1\nmiss\nhit 2\nhit 3\n");

        var read = Read(contains: "hit", tail: 2);

        Assert.Equal(["hit 2", "hit 3"], read.Lines);
        Assert.True(read.Truncated);
    }

    [Fact]
    public void Search_DoesNotTrimTheTerm()
    {
        Write("ab\na b\n");

        Assert.Equal(["a b"], Read(contains: " b").Lines);
    }

    [Fact]
    public void Forward_PagesEveryCrlfLineOnce()
    {
        Write("a\r\nb\r\n\r\nc\r\nd\r\ne\r\n");
        var seen = new List<string>();
        long offset = 0;
        ShellJobLogRead read;
        var calls = 0;

        do
        {
            read = Read(since: offset, tail: 2);
            seen.AddRange(read.Lines);
            offset = read.NextOffset;
        }
        while (read.Truncated && ++calls < 10);

        Assert.Equal(["a", "b", "c", "d", "e"], seen);
        Assert.False(read.Truncated);
        Assert.Empty(Read(since: offset).Lines);
    }

    [Fact]
    public void Forward_HoldsBackUnfinishedLineWhileRunning()
    {
        Write("one\ntw");
        var first = Read(since: 0, running: true);

        Assert.Equal(["one"], first.Lines);
        Assert.False(first.Truncated);
        Assert.Equal(4, first.NextOffset);

        Write("one\ntwo\n");
        Assert.Equal(["two"], Read(since: first.NextOffset, running: true).Lines);
    }

    [Fact]
    public void Forward_ReturnsUnfinishedLineOnceTheJobHasFinished()
    {
        Write("one\ntw");

        var read = Read(since: 0, running: false);

        Assert.Equal(["one", "tw"], read.Lines);
        Assert.Equal(6, read.NextOffset);
    }

    [Fact]
    public void Forward_SearchStopsBeforeTheNextMatchThatDoesNotFit()
    {
        Write("hit 1\nmiss\nhit 2\n");

        var first = Read(contains: "hit", since: 0, tail: 1);

        Assert.Equal(["hit 1"], first.Lines);
        Assert.True(first.Truncated);
        Assert.Equal(11, first.NextOffset);

        var second = Read(contains: "hit", since: first.NextOffset, tail: 1);
        Assert.Equal(["hit 2"], second.Lines);
        Assert.False(second.Truncated);
    }

    [Fact]
    public void Forward_KeepsLinesWholeAcrossChunkBoundaries()
    {
        var lines = Enumerable.Range(0, 5_000).Select(i => $"line {i:D5} {new string('x', 20)}").ToArray();
        Write(string.Join('\n', lines) + "\n");
        var seen = new List<string>();
        long offset = 0;
        ShellJobLogRead read;

        do
        {
            read = Read(since: offset, tail: 2_000, maxBytes: 1_048_576);
            seen.AddRange(read.Lines);
            offset = read.NextOffset;
        }
        while (read.Truncated);

        Assert.Equal(lines, seen);
    }

    [Fact]
    public void Forward_CutsAnOverLongLineOnACharacterBoundaryAndAdvances()
    {
        Write(new string('é', 2_000) + "\nnext\n");

        var first = Read(since: 0, maxBytes: 1_024);

        var cut = Assert.Single(first.Lines);
        Assert.Equal(new string('é', 511), cut);
        Assert.True(first.Truncated);
        Assert.Equal(["next"], Read(since: first.NextOffset, maxBytes: 1_024).Lines);
    }

    [Fact]
    public void Search_MatchesTextPastTheCut()
    {
        Write(new string('x', 3_000) + "needle\n");

        var read = Read(contains: "needle", maxBytes: 1_024);

        Assert.Equal(1_023, Assert.Single(read.Lines).Length);
    }

    [Fact]
    public void ByteOrderMark_CountsInOffsetsButNotInText()
    {
        File.WriteAllBytes(_path, [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n']);

        var read = Read(since: 0);

        Assert.Equal(["a"], read.Lines);
        Assert.Equal(5, read.NextOffset);
    }

    [Fact]
    public void Reads_WhileAnotherHandleIsWriting()
    {
        using var writer = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        writer.Write(Encoding.UTF8.GetBytes("live\n"));
        writer.Flush();

        Assert.Equal(["live"], Read(since: 0, running: true).Lines);
        Assert.Equal(["live"], Read(contains: "live", running: true).Lines);
        Assert.Equal(["live"], Read(running: true).Lines);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void BadOffset_Throws(long offset)
    {
        Write("one\n");

        Assert.Throws<ArgumentOutOfRangeException>(() => Read(since: offset));
    }

    [Fact]
    public void MissingFile_ReturnsNothingAndKeepsTheOffset()
    {
        var read = Read(since: 7);

        Assert.Empty(read.Lines);
        Assert.False(read.Truncated);
        Assert.Equal(7, read.NextOffset);
        Assert.Equal(0, Read().NextOffset);
    }

    public void Dispose() => File.Delete(_path);
}
```

- [ ] **Step 2: Run the tests.** Expected: build FAILS because `ShellJobLogReader` and `ShellJobLogRead` do not exist.

- [ ] **Step 3: Create `ShellJobLogReader.cs`** with exactly this content:

```csharp
using System.Text;

namespace Eling.Backend.Shell;

/// <summary>One read of a job log, before the job's identity is attached.</summary>
internal sealed record ShellJobLogRead(string[] Lines, bool Truncated, long NextOffset);

/// <summary>
/// Reads a job log that the writing shell may still hold open. Every read works
/// against the length the file had when it was opened, so a fast writer cannot
/// keep a call running. Offsets are byte positions in the file.
/// </summary>
internal static class ShellJobLogReader
{
    private const int ChunkSize = 65_536;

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
            ? ReadEnd(stream, length, tail, maxBytes)
            : SearchAll(stream, length, tail, maxBytes, needle, running);
    }

    /// <summary>
    /// The last lines, read from a byte window so the whole file is never loaded.
    /// A first line the window cuts through is dropped rather than shown mangled.
    /// </summary>
    private static ShellJobLogRead ReadEnd(FileStream stream, long length, int tail, int maxBytes)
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
        return new ShellJobLogRead([.. selected], truncated, EndOfLastCompleteLine(stream, length));
    }

    private static ShellJobLogRead ReadForward(
        FileStream stream, long start, long length, int tail, int maxBytes, string? needle, bool running)
    {
        var selected = new List<string>();
        var bytes = 0;
        var consumed = start;

        foreach (var (text, end, complete) in Lines(stream, start, length))
        {
            if (!complete && running)
            {
                break;
            }

            if (text.Length > 0 && Matches(text, needle))
            {
                var lineBytes = Encoding.UTF8.GetByteCount(text) + 1;
                var fits = selected.Count < tail && bytes + lineBytes <= maxBytes;
                if (!fits && selected.Count > 0)
                {
                    return new ShellJobLogRead([.. selected], true, consumed);
                }

                // A line too long on its own is cut and consumed whole, so the
                // cursor always moves.
                var line = Cut(text, maxBytes - 1);
                selected.Add(line);
                bytes += Encoding.UTF8.GetByteCount(line) + 1;
            }

            consumed = end;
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

        foreach (var (text, end, complete) in Lines(stream, 0, length))
        {
            if (!complete && running)
            {
                break;
            }

            consumed = end;
            if (text.Length == 0 || !Matches(text, needle))
            {
                continue;
            }

            var line = Cut(text, maxBytes - 1);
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
    private static IEnumerable<(string Text, long End, bool Complete)> Lines(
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
                yield return (Decode(pending, lineStart), end, true);
                pending.SetLength(0);
                lineStart = end;
                from = i + 1;
            }

            pending.Write(chunk, from, read - from);
            position += read;
        }

        if (pending.Length > 0)
        {
            yield return (Decode(pending, lineStart), position, false);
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

    private static long EndOfLastCompleteLine(FileStream stream, long length)
    {
        var chunk = new byte[4_096];
        var position = length;
        while (position > 0)
        {
            var size = (int)Math.Min(chunk.Length, position);
            position -= size;
            stream.Position = position;
            stream.ReadExactly(chunk, 0, size);
            for (var i = size - 1; i >= 0; i--)
            {
                if (chunk[i] is (byte)'\n' or (byte)'\r')
                {
                    return position + i + 1;
                }
            }
        }

        return 0;
    }
}
```

The tests use `ShellJobLogReader` and `ShellJobLogRead`, which are `internal`. Check whether `Eling.Backend` already has `InternalsVisibleTo` for `Eling.Backend.Tests` (search for `InternalsVisibleTo`). If it does not, make both types `public` instead; do not add the attribute.

- [ ] **Step 4: Add the result field.** In `ShellJobLogTail.cs`, append `long NextOffset` as the last record parameter, after `bool Truncated`.

- [ ] **Step 5: Delegate from the store.** In `ShellJobStore.cs`, delete `ReadTailRecord` and `ReadLinesShared` (keep `ReadTextShared`; reconciliation uses it) and replace `ReadTail` with:

```csharp
    public ShellJobLogTail ReadTail(
        string id, int tail, int maxBytes, string? contains = null, long? sinceOffset = null)
    {
        // Only the registry snapshot is taken under the cross-process lock.
        // The log itself can be large and is written continuously; reading it
        // under the lock would block every other host's start/stop.
        var record = Read(() => _shellJobs.FirstOrDefault(job => job.Id == id)
            ?? throw new KeyNotFoundException($"Unknown job {id}."));

        var read = ShellJobLogReader.Read(
            record.LogPath,
            Math.Clamp(tail, 1, 2_000),
            Math.Clamp(maxBytes, 1_024, 1_048_576),
            contains,
            sinceOffset,
            record.Status == ShellJobStatus.Running);

        return new ShellJobLogTail(id, record.Status, read.Lines, read.Truncated, read.NextOffset);
    }
```

Remove `using System.Text;` from the store only if nothing else there needs it.

- [ ] **Step 6: Run the tests** (command in Execution notes). Expected: PASS, including the existing `ReadTail_ClampsAndReportsTruncation`.

---

### Task 2: MCP tool and agent-facing text

**Files:**
- Modify: `src/backend/Eling.Backend/Mcp/Tools/ShellJobTools.cs` (`LogAsync`)
- Modify: `src/backend/Eling.Backend/Tools/ToolCatalog.cs` (the `shell_job_log` entry)
- Modify: `src/backend/Eling.Backend/Mcp/ServerInstructions.cs` (the sentence naming `shell_job_log`)
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobToolTests.cs`

**Interfaces:**
- Consumes: `ShellJobStore.ReadTail(id, tail, maxBytes, contains, sinceOffset)` from Task 1.
- Produces: `LogAsync(string jobId, int? tail = null, int? maxBytes = null, string? contains = null, long? sinceOffset = null)`.

- [ ] **Step 1: Write the failing tests** in `ShellJobToolTests.cs`, before `Catalog_ContainsTheFourNewTools`:

```csharp
    [Fact]
    public async Task Log_SearchesAndFollowsWithOffsets()
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.Parse("2026-11-30T00:00:00Z"));
        File.WriteAllText(record.LogPath, "error: first\nfine\n");
        _jobStore.Add(record);

        var found = Parse(await _tools.LogAsync("a", contains: "ERROR"));
        Assert.Equal(["error: first"], found.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
        var offset = found.GetProperty("nextOffset").GetInt64();
        Assert.Equal(18, offset);

        File.AppendAllText(record.LogPath, "later\n");
        var next = Parse(await _tools.LogAsync("a", sinceOffset: offset));

        Assert.Equal(["later"], next.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
        Assert.False(next.GetProperty("truncated").GetBoolean());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(999)]
    public async Task Log_BadOffset_ReturnsInvalidArgument(long offset)
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.Parse("2026-11-30T00:00:00Z"));
        File.WriteAllText(record.LogPath, "one\n");
        _jobStore.Add(record);

        Assert.Equal("invalid_argument", Code(await _tools.LogAsync("a", sinceOffset: offset)));
    }
```

- [ ] **Step 2: Run the tests.** Expected: build FAILS because `LogAsync` has no `contains` or `sinceOffset` parameter.

- [ ] **Step 3: Update `LogAsync`.** Replace its `[McpServerTool]` description with exactly:

`Read a shell job's log. With no options it returns the last lines. contains searches the whole log (case-insensitive text, not regex) and returns the last matches. sinceOffset reads forward from a byte position and returns the first lines after it: pass the nextOffset of an earlier result to get only new output, and repeat while truncated is true. The two can be combined. While the job runs, an unfinished last line is held back from searches and offset reads. tail is the maximum number of lines, default 200 (clamped to 1-2000); maxBytes defaults to the configured output cap (clamped to 1024-1048576).`

Add the two parameters after `maxBytes`, with these descriptions:
- `string? contains = null`: `Only return lines containing this text.`
- `long? sinceOffset = null`: `Byte offset from an earlier nextOffset; 0 reads from the start.`

Pass both to `ReadTail`. Add a second catch after the `KeyNotFoundException` one:

```csharp
        catch (ArgumentOutOfRangeException ex)
        {
            _shellLogger?.LogDebug(ex, "shell_job_log got a bad offset for job {JobId}", jobId);
            return Task.FromResult(ShellGuard.ErrorEnvelope(ex.Message, "invalid_argument"));
        }
```

- [ ] **Step 4: Update the catalog entry** description to: `Read, search or follow a background shell job's log.`

- [ ] **Step 5: Update `ServerInstructions.cs`.** In the "Long-running commands use" string, replace `` `shell_job_log` (tail) `` with `` `shell_job_log` (last lines; `contains` searches the whole log, `sinceOffset` with the returned `nextOffset` reads only new lines) ``. Change nothing else in that file.

- [ ] **Step 6: Run the tests.** Then also run every test that pins agent-facing text or conventions:
  `$env:ELING_OUTPUT_ROOT=".bin-test"; dotnet test tests/Eling.Backend.Tests --artifacts-path .bin-test --filter "FullyQualifiedName~Shell|FullyQualifiedName~Instructions|FullyQualifiedName~ToolCatalog|FullyQualifiedName~Convention"`
  Expected: PASS.

---

### After both tasks (controller only)

- [ ] Run the full backend suite once with the same output root. Report any failure outside the shell tests without fixing it.
- [ ] Call `shell_job_log` against a real job through the dev MCP server with `contains`, then with `sinceOffset`. If the dev server is still running the old binary, or shell jobs are disabled, say so instead of claiming it was verified.
- [ ] Add a "Shipped result" section to the spec: what changed from the design, and the verification results.
