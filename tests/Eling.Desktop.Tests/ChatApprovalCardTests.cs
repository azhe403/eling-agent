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
    [InlineData("db_query", """{"sql":"SELECT 1"}""", "only this exact query on this connection and database")]
    [InlineData("memory_save", """{"content":"x","scope":"global"}""", "this scope (global)")]
    [InlineData("memory_save", """{"content":"x"}""", "this scope (project-local)")]
    [InlineData("memory_save", """{"content":"x","scope":"project","project":"parent"}""", "this scope (project, project parent)")]
    [InlineData("file_write", """{"path":"a"}""", "every later file_write call")]
    [InlineData("codebase_index", "{}", "every later codebase_index call")]
    [InlineData("Bash", """{"command":"ls"}""", "only later Bash calls with exactly the same input. Only the description may differ.")]
    [InlineData("Edit", """{"file_path":"a"}""", "only later Edit calls with exactly the same input.")]
    [InlineData("WebFetch", """{"url":"a"}""", "only later WebFetch calls with exactly the same input.")]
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

    [Theory]
    [InlineData("bash")]
    [InlineData("BASH")]
    [InlineData("Bash ")]
    [InlineData("B\u0430sh")]
    [InlineData("File_write")]
    [InlineData("mcp__other__Bash")]
    public void UnknownTool_GetsNoClaimAndNoKnownSummary(string tool)
    {
        const string arguments = """{"file_path":"a","command":"ls"}""";
        var card = Card(tool, arguments);

        Assert.StartsWith("This app does not know", card.SessionScopeText);
        Assert.DoesNotContain("later", card.SessionScopeText);
        Assert.Equal($"Use {tool}", Summary(tool, arguments));
        Assert.Equal("\"file_path\"", card.Details[0].Label);
    }

    [Fact]
    public void ACallTheBackendCouldNotCheck_IsGrantedOnlyOnce()
    {
        var card = new ChatApprovalRow(
            new StreamApproval("a1", "t1", "file_write", "not json", "Eling could not check what this call does."),
            (_, _) => Task.FromResult<string?>(null));

        Assert.EndsWith("covers only this one call.", card.SessionScopeText);
    }

    [Theory]
    [InlineData("Bash", """{"command":"ls -l","description":"List","timeout":5,"run_in_background":true}""", "Run ls -l", "Command,Description,Timeout in milliseconds,Run in background")]
    [InlineData("Read", """{"file_path":"/work/a/src/x.cs","offset":3,"limit":9}""", "Read src/x.cs", "File,First line,Number of lines")]
    [InlineData("Write", """{"file_path":"/etc/hosts","content":"x"}""", "Write /etc/hosts", "File,Content")]
    [InlineData("Edit", """{"file_path":"/work/a/x.cs","old_string":"a","new_string":"b","replace_all":false}""", "Edit x.cs", "File,Old text,New text,Replace all matches")]
    [InlineData("NotebookEdit", """{"notebook_path":"/work/a/n.ipynb","new_source":"b"}""", "Edit notebook n.ipynb", "Notebook,New text")]
    [InlineData("Glob", """{"pattern":"**/*.cs","path":"/work/a"}""", "Find files **/*.cs", "Pattern,Folder")]
    [InlineData("Grep", """{"pattern":"TODO","-n":true}""", "Search files for TODO", "Pattern,\"-n\"")]
    [InlineData("WebSearch", """{"query":"avalonia"}""", "Search the web for avalonia", "Query")]
    [InlineData("WebFetch", """{"url":"https://example.test","prompt":"p"}""", "Fetch https://example.test", "Address,Prompt")]
    [InlineData("Task", """{"description":"Find it","prompt":"p","subagent_type":"Explore"}""", "Run subagent Find it", "Description,Prompt,Agent type")]
    [InlineData("Agent", """{"description":"Find it","prompt":"p"}""", "Run subagent Find it", "Description,Prompt")]
    public void ClaudeCodeTools_HaveReadableCardsAndRows(string tool, string arguments, string summary, string labels)
    {
        Assert.Equal(summary, new ChatToolRow("t1", tool, arguments, workspace: "/work/a").Summary);
        Assert.Equal(labels, string.Join(",", Card(tool, arguments).Details.Select(detail => detail.Label)));
    }

    [Fact]
    public void FieldsOfAnotherTool_StayQuoted()
    {
        Assert.Equal(["Command", "\"file_path\""], Card("Bash", """{"command":"ls","file_path":"x"}""").Details.Select(detail => detail.Label));
        Assert.Equal(["Path", "\"file_path\""], Card("file_write", """{"path":"a","file_path":"b"}""").Details.Select(detail => detail.Label));
    }

    [Fact]
    public void ClaudeEdit_TintsOldAndNewText()
    {
        var eling = Card("file_edit", """{"oldString":"a","newString":"b"}""").Details;
        var claude = Card("Edit", """{"old_string":"a","new_string":"b"}""").Details;

        Assert.Equal(eling.Select(detail => detail.BackgroundColor), claude.Select(detail => detail.BackgroundColor));
        Assert.NotEqual(claude[0].BackgroundColor, claude[1].BackgroundColor);
    }

    [Theory]
    [InlineData("/work/a/src/x.cs", "/work/a/", "src/x.cs")]
    [InlineData("/work/ab/x.cs", "/work/a", "/work/ab/x.cs")]
    [InlineData("/work/A/x.cs", "/work/a", "/work/A/x.cs")]
    [InlineData("/work/a/../b/x.cs", "/work/a", "/work/a/../b/x.cs")]
    [InlineData("/work/a//etc/x", "/work/a", "/work/a//etc/x")]
    [InlineData("/work/a", "/work/a", "/work/a")]
    [InlineData("/etc/x", "/", "/etc/x")]
    [InlineData("/work/a/x", null, "/work/a/x")]
    [InlineData(@"C:\Work\a\src\x.cs", @"c:\work\a", @"src\x.cs")]
    [InlineData(@"C:\work\a\..\x.cs", @"C:\work\a", @"C:\work\a\..\x.cs")]
    public void PathInsideTheWorkspace_IsShortened(string path, string? workspace, string expected) =>
        Assert.Equal(expected, WorkspacePath.Shorten(path, workspace));

    [Fact]
    public void ReopenedHistory_ShortensPathsToo()
    {
        var stored = new ChatMessageDto("assistant", "", null, ToolCalls: [new ToolCallDto("t1", "Read", """{"file_path":"/work/a/x.cs"}""")]);

        Assert.Equal("Read x.cs", Assert.IsType<ChatToolRow>(Assert.Single(ChatHistoryRows.Build([stored], "/work/a"))).Summary);
    }
}
