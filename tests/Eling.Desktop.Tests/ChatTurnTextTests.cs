using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

/// <summary>Streamed text is shown in groups, and never lost at the end of a turn.</summary>
public class ChatTurnTextTests
{
    private readonly List<ChatMessageRow> _rows = [];
    private int _flushRequests;

    private ChatTurn NewTurn() => new(_rows, (_, _) => Task.FromResult<string?>(null), _ => _flushRequests++);

    [Fact]
    public void ManyDeltas_ChangeTheRowOncePerFlush()
    {
        var turn = NewTurn();
        turn.Apply(new StreamDelta("```"));
        var changes = 0;
        _rows[0].PropertyChanged += (_, e) => changes += e.PropertyName == nameof(ChatMessageRow.Text) ? 1 : 0;

        for (var i = 0; i < 100; i++) turn.Apply(new StreamDelta("x"));

        Assert.Equal(0, changes);
        Assert.Equal(1, _flushRequests);
        turn.FlushText();
        Assert.Equal(1, changes);
        Assert.Equal("```" + new string('x', 100), _rows[0].Text);

        turn.Apply(new StreamDelta("y"));
        Assert.Equal(2, _flushRequests);
    }

    [Theory]
    [InlineData(5, 75)]
    [InlineData(10_000, 100)]
    [InlineData(100_000, 325)]
    [InlineData(1_000_000, 400)]
    public void LongerText_IsShownLessOften(int length, int expectedMs)
    {
        var turn = NewTurn();
        turn.Apply(new StreamDelta(new string('x', length)));
        turn.Apply(new StreamDelta("y"));

        Assert.Equal(expectedMs, turn.FlushDelay.TotalMilliseconds);
    }

    [Theory]
    [InlineData("done")]
    [InlineData("stopped")]
    [InlineData("failed")]
    [InlineData("tool")]
    public void TheLastText_IsShown_HoweverTheAnswerEnds(string end)
    {
        var turn = NewTurn();
        turn.Apply(new StreamDelta("he"));
        turn.Apply(new StreamDelta("llo"));

        switch (end)
        {
            case "done": turn.Apply(new StreamDone(new TurnDto("c1", "hello", []))); break;
            case "failed": turn.Apply(new StreamFailed("broke")); break;
            case "tool": turn.Apply(new StreamTool("t1", "glob", "{}")); break;
            default: turn.Close(); break;
        }

        Assert.Equal("hello", Assert.Single(_rows, row => row.IsAssistant).Text);
    }

    [Fact]
    public void ThinkingAndAnswer_KeepTheirOwnText()
    {
        var turn = NewTurn();
        turn.Apply(new StreamReasoning("a"));
        turn.Apply(new StreamReasoning("b"));
        turn.Apply(new StreamDelta("c"));
        turn.Apply(new StreamDelta("d"));
        turn.Close();

        Assert.Equal(["ab", "cd"], _rows.Select(row => row.Text));
    }
}
