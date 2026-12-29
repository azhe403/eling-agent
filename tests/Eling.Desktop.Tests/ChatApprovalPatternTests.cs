using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

public class ChatApprovalPatternTests
{
    private static StreamApproval Request(params string[] suggestions) =>
        new("a1", "t1", "Bash", """{"command":"git diff; ls"}""", null, suggestions);

    [Fact]
    public async Task AllowAndSave_SendsTheSelectedPatternsAsEdited()
    {
        var sent = new List<string>();
        var card = new ChatApprovalRow(Request("git diff *", "ls *"), (row, decision) =>
        {
            sent.Add($"{decision}: {string.Join(", ", row.PatternsToSave)}");
            return Task.FromResult<string?>(null);
        });
        card.Patterns[0].Pattern = " git diff --stat * ";
        card.Patterns[1].IsSelected = false;

        await card.AllowAndSaveAsync();

        Assert.Equal(["allow: git diff --stat *"], sent);
        Assert.Equal("Allowed, patterns saved", card.OutcomeText);
    }

    [Fact]
    public void OnlyAFamilyOfCommandsStartsSelected()
    {
        var card = new ChatApprovalRow(Request("git diff *", "pnpm run test"), (_, _) => Task.FromResult<string?>(null));

        Assert.Equal([true, false], card.Patterns.Select(row => row.IsSelected));
    }

    [Fact]
    public async Task AllowAndSave_NeedsASelectedPattern()
    {
        var card = new ChatApprovalRow(Request("ls *"), (_, _) => throw new InvalidOperationException("nothing to send"));
        card.Patterns[0].IsSelected = false;

        await card.AllowAndSaveAsync();

        Assert.True(card.IsPending);
        Assert.NotEmpty(card.Error);
    }

    [Fact]
    public async Task ARefusedPattern_LeavesTheCardAnswerableWithoutSavingAnything()
    {
        var card = new ChatApprovalRow(Request("ls *"), (row, _) =>
            Task.FromResult(row.PatternsToSave.Count > 0 ? "rejected" : null));

        await card.AllowAndSaveAsync();
        Assert.True(card.IsPending);

        await card.AllowAsync();

        Assert.Equal("Allowed", card.OutcomeText);
    }
}
