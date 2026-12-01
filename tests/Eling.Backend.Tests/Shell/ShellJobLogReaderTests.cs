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

    [Fact]
    public void Tail_SurvivesLogShrinkingBeforeTheBackwardScan()
    {
        // Ten records of 1,000 characters plus a line break: 10,010 bytes. Record k
        // ends its line break at byte 1,001 * k + 1,000.
        var records = Enumerable.Range(0, 10).Select(i => $"{i}{new string('x', 999)}");
        Write(string.Join('\n', records) + "\n");

        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var read = ShellJobLogReader.Read(
            stream, tail: 200, maxBytes: 65_536, contains: null, sinceOffset: null, running: false,
            beforeBackwardScan: () =>
            {
                using var truncator = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                truncator.SetLength(4_500);
            });

        Assert.Equal(10, read.Lines.Length);
        // The last complete line still on disk is record 3, which ends at byte 4,004.
        Assert.Equal(4_004, read.NextOffset);
        Assert.True(read.NextOffset <= new FileInfo(_path).Length);
    }

    public void Dispose() => File.Delete(_path);
}
