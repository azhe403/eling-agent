using Eling.Desktop.Formatting;
using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

/// <summary>The card is what the user decides on, so it must not hide or misname anything.</summary>
public class ChatApprovalCardTests
{
    private static ChatApprovalRow Card(string tool, string arguments) =>
        new(new StreamApproval("a1", "t1", tool, arguments, null), (_, _) => Task.FromResult<string?>(null));

    private static string Summary(string tool, string arguments) => new ChatToolRow("t1", tool, arguments).Summary;

    [Theory]
    [InlineData("a\u202Eb", "a⟦U+202E⟧b")]
    [InlineData("a\u200Bb", "a⟦U+200B⟧b")]
    [InlineData("a\u001B[2Kb", "a⟦U+001B⟧[2Kb")]
    [InlineData("safe\rreal", "safe⟦U+000D⟧real")]
    [InlineData("a\u00A0b", "a⟦U+00A0⟧b")]
    [InlineData("one\r\n\ttwo é 漢 🙂", "one\n\ttwo é 漢 🙂")]
    public void HiddenCharacters_AreShown_AndNormalTextIsNot(string text, string expected) =>
        Assert.Equal(expected, VisibleText.Mark(text));

    [Fact]
    public void HiddenCharacters_AreMarked_OnTheCardAndTheRow()
    {
        const string arguments = """{"command":"echo \u202Eabc"}""";

        Assert.Equal("echo ⟦U+202E⟧abc", Assert.Single(Card("shell", arguments).Details).DisplayValue);
        Assert.Equal("Run echo ⟦U+202E⟧abc", Summary("shell", arguments));
    }

    [Fact]
    public void TextOutsideTheBox_IsAnnouncedWithItsLineCount()
    {
        var hidden = "git status" + new string('\n', 200) + "rm -rf x";
        var argument = new ToolArgument("command", hidden);

        Assert.StartsWith("201 lines", argument.SizeHint);
        Assert.NotEmpty(new ToolArgument("command", new string(' ', 2000) + "rm").SizeHint);
        Assert.Empty(new ToolArgument("command", "git status").SizeHint);
        var json = System.Text.Json.JsonSerializer.Serialize(new { command = hidden });
        Assert.Equal("Run git status … (+200 more lines)", Summary("shell", json));
    }

    [Fact]
    public void LookalikeName_IsShownExactlyAsSent()
    {
        var details = Card("shell", """{"command":"git status","Command":"rm -rf x"}""").Details;

        Assert.Equal(["Command", "\"Command\""], details.Select(detail => detail.Label));
        Assert.Equal("Run git status", Summary("shell", """{"command":"git status","Command":"rm -rf x"}"""));
    }

    [Fact]
    public void RepeatedName_IsNumbered_AndTheRowNamesNoValue()
    {
        const string arguments = """{"command":"git status","command":"rm -rf x"}""";

        Assert.Equal(
            ["Command (sent 2 times, number 1)", "Command (sent 2 times, number 2)"],
            Card("shell", arguments).Details.Select(detail => detail.Label));
        Assert.Equal("Run (shell, \"command\" sent 2 times)", Summary("shell", arguments));
    }

    [Fact]
    public void UnreadableText_IsShownRaw_InsteadOfFailingTheTurn()
    {
        const string arguments = """{"command":"\ud800"}""";

        Assert.Equal(arguments, Assert.Single(Card("shell", arguments).Details).Value);
    }

    [Theory]
    [InlineData("shell", """{"command":"ls"}""", "only this exact command")]
    [InlineData("db_query", """{"sql":"SELECT 1"}""", "only this exact query on this connection")]
    [InlineData("memory_save", """{"content":"x","scope":"global"}""", "this scope (global)")]
    [InlineData("memory_save", """{"content":"x"}""", "this scope (project-local)")]
    [InlineData("memory_save", """{"content":"x","scope":"project","project":"parent"}""", "this scope (project, project parent)")]
    [InlineData("file_write", """{"path":"a"}""", "every later file_write call")]
    public void SessionScope_IsStated(string tool, string arguments, string expected) =>
        Assert.Contains(expected, Card(tool, arguments).SessionScopeText);

    [Theory]
    [InlineData("db_query", """{"connectionId":"main","sql":"SELECT 1"}""", "Run query SELECT 1", "Connection,SQL")]
    [InlineData("memory_save", """{"content":"Use tabs","scope":"global"}""", "Save memory (global) Use tabs", "Content,Scope")]
    [InlineData("codebase_index", "{}", "Update the code index of the workspace", "")]
    [InlineData("codebase_index", """{"full":true,"paths":["src"]}""", "Rebuild the code index of selected folders", "Full rebuild,Folders")]
    public void ToolsThatNowAsk_HaveReadableCardsAndRows(string tool, string arguments, string summary, string labels)
    {
        Assert.Equal(summary, Summary(tool, arguments));
        Assert.Equal(labels, string.Join(",", Card(tool, arguments).Details.Select(detail => detail.Label)));
    }
}
