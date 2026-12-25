using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

/// <summary>
/// A single chat history can carry megabytes of tool output. Building the JSON tree
/// for every row while loading it, with every row expanded, is what pushed the
/// window past 4 GB and stopped it responding, so the tree is built on demand.
/// </summary>
public class ChatMessageRowTests
{
    private const string JsonPayload = """{"alpha":1,"beta":{"gamma":[1,2,3]}}""";

    private static ChatToolRow FinishedTool(string output, bool isError = false, string arguments = "{}")
    {
        var row = new ChatToolRow("t1", "file_read", arguments);
        row.Finish(output, isError ? ToolOutcome.Error : ToolOutcome.Ok, 1500);
        return row;
    }

    [Fact]
    public void CollapsedRow_BuildsNoContent()
    {
        var row = FinishedTool(JsonPayload);

        Assert.False(row.IsExpanded);
        Assert.True(row.HasTree);
        Assert.Empty(row.TreeNodes);
        Assert.Empty(row.CodeBlocks);
    }

    [Fact]
    public void ExpandingTheRow_BuildsTheTreeOnDemand_AndAnnouncesIt()
    {
        var row = FinishedTool(JsonPayload);
        var raised = new List<string?>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        row.ToggleExpand();

        Assert.NotEmpty(row.TreeNodes);
        Assert.Contains(nameof(ChatToolRow.TreeNodes), raised);
    }

    [Fact]
    public void CodeMode_ReplacesTheTreeWithTheRawPayload()
    {
        var row = FinishedTool(JsonPayload);
        row.ToggleExpand();

        row.ToggleMode();

        Assert.Empty(row.TreeNodes);
        Assert.Contains("alpha", Assert.Single(row.CodeBlocks).Content);
    }

    [Theory]
    [InlineData("Error: file not found", true)]
    [InlineData("plain text", false)]
    public void OutputThatIsNotJson_IsShownAsText(string output, bool isError)
    {
        var row = FinishedTool(output, isError);
        row.ToggleExpand();

        Assert.False(row.HasTree);
        Assert.Equal(output, Assert.Single(row.CodeBlocks).Content);
    }

    [Fact]
    public void Append_GrowsTheSameRow_AndRaisesText()
    {
        var row = new ChatMessageRow("Assistant", "he");
        var raised = 0;
        row.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(ChatMessageRow.Text) ? 1 : 0;

        row.Append("llo");

        Assert.Equal("hello", row.Text);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Summary_ReadsAsDoneOnlyAfterTheToolRan()
    {
        var row = new ChatToolRow("t1", "shell", """{"command":"git status"}""");
        Assert.Equal("Run git status", row.Summary);

        row.Finish("clean", ToolOutcome.Ok, 1500);

        Assert.Equal("Ran git status", row.Summary);
        Assert.Equal("done", row.StateText);
        Assert.Equal("1.5 s", row.RunningTime);
    }

    [Theory]
    [InlineData("file_read", """{"path":"src/a.cs"}""", "Read src/a.cs")]
    [InlineData("custom_tool", """{"x":1}""", "Used custom_tool")]
    [InlineData("shell", "not json", "Ran (shell)")]
    [InlineData("shell", """{"command":"one\ntwo"}""", "Ran one … (+1 more line)")]
    public void Summary_DescribesTheCall(string tool, string arguments, string expected)
    {
        var row = new ChatToolRow("t1", tool, arguments);
        row.Finish("", ToolOutcome.Ok, null);

        Assert.Equal(expected, row.Summary);
    }
}
