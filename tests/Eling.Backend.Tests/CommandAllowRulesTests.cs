using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

public sealed class CommandAllowRulesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-allow-{Guid.NewGuid():N}");
    private readonly AllowRuleStore _store;
    private readonly AgentApprovalBroker _broker;

    public CommandAllowRulesTests()
    {
        _store = new AllowRuleStore(_root, NullLogger<AllowRuleStore>.Instance);
        _broker = new AgentApprovalBroker(new CommandAllowRules(_store));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Workspace(string name) => Path.Combine(_root, name);

    private static CommandRequest Command(string line) => new(line, ShellDialect.Posix);

    [Fact]
    public void IsAllowed_NeedsEveryCommandToMatch()
    {
        Assert.True(_store.Add(["git status *"]));

        Assert.True(_broker.IsAllowedByRule(Workspace("a"), Command("git status --short")));
        Assert.False(_broker.IsAllowedByRule(Workspace("a"), Command("git status; rm -rf x")));
        Assert.True(_broker.IsAllowedByRule(Workspace("b"), Command("git status")));
    }

    [Fact]
    public void Offer_SuggestsOnlyTheCommandsNotYetCovered()
    {
        _store.Add(["git status *"]);

        var offer = _broker.Offer(Workspace("a"), Command("git status; git diff; git diff --stat; ls"))!;

        Assert.Equal(["git diff *", "ls *"], offer.Suggestions);
        Assert.Null(offer.Note);
    }

    [Theory]
    [InlineData("cat ~/key")]
    [InlineData("cat /etc/passwd")]
    [InlineData("cat ../secret")]
    [InlineData("cat docs/../../secret")]
    [InlineData("cat --file=../secret")]
    [InlineData("cat -f/etc/passwd")]
    [InlineData("cd")]
    [InlineData("cd -")]
    [InlineData("cd ..")]
    public void APathOutsideTheWorkspace_IsAskedAndGetsNoSuggestion(string line)
    {
        _store.Add(["cat *", "cd *", "cd"]);

        Assert.False(_broker.IsAllowedByRule(Workspace("a"), Command(line)));
        var offer = _broker.Offer(Workspace("a"), Command(line))!;
        Assert.Empty(offer.Suggestions);
        Assert.NotNull(offer.Note);
    }

    [Theory]
    [InlineData("ls .*")]
    [InlineData("grep -r token src/.*")]
    [InlineData("ls .?")]
    [InlineData("ls [.][.]")]
    public void AGlobThatCanExpandToTheParentFolder_IsAsked(string line)
    {
        _store.Add(["ls *", "grep *"]);

        Assert.False(_broker.IsAllowedByRule(Workspace("a"), Command(line)));
    }

    [Theory]
    [InlineData("git log --output=keep.txt")]
    [InlineData("git show --output keep.txt HEAD")]
    [InlineData("git diff --output=keep.txt")]
    public void AnOutputOption_IsAskedAndGetsNoSuggestion(string line)
    {
        _store.Add(["git log *", "git show *", "git diff *"]);

        Assert.False(_broker.IsAllowedByRule(Workspace("a"), Command(line)));
        Assert.Empty(_broker.Offer(Workspace("a"), Command(line))!.Suggestions);
    }

    [Fact]
    public void CmdSwitchesAreNotPaths_ButARootedFolderIs()
    {
        _store.Add(["dir *"]);

        Assert.True(_broker.IsAllowedByRule(Workspace("a"), new CommandRequest("dir /s /b", ShellDialect.Cmd)));
        Assert.False(_broker.IsAllowedByRule(Workspace("a"), new CommandRequest("dir /Users", ShellDialect.Cmd)));
    }

    [Fact]
    public void APathInsideTheWorkspace_IsAllowed()
    {
        _store.Add(["cat *", "git diff *"]);

        var inside = Command($"cat {Workspace("a")}/x docs/y");
        Assert.True(_broker.IsAllowedByRule(Workspace("a"), inside));
        Assert.True(_broker.IsAllowedByRule(Workspace("a"), Command("git diff main..dev HEAD~1")));
    }

    [Fact]
    public async Task AllowAndSave_ReleasesTheOtherCallsThePatternCovers()
    {
        using var asked = _broker.Open("chat-1", "g1", Workspace("a"), Command("git diff"));
        using var covered = _broker.Open("chat-2", "g2", Workspace("a"), Command("git diff --stat"));
        using var elsewhere = _broker.Open("chat-3", "g3", Workspace("b"), Command("git diff"));

        var result = _broker.AllowAndSave("chat-1", asked.Id, ["git diff *"]);

        Assert.Equal(PatternSaveResult.Saved, result);
        Assert.Equal(ApprovalDecision.Allow, (await asked.WaitAsync(CancellationToken.None)).Decision);
        Assert.Equal(ApprovalDecision.Allow, (await covered.WaitAsync(CancellationToken.None)).Decision);
        Assert.Equal(ApprovalDecision.Allow, (await elsewhere.WaitAsync(CancellationToken.None)).Decision);
        Assert.Equal(["git diff *"], _store.List());
    }

    [Fact]
    public void AllowAndSave_AnswersNothingWhenAPatternIsInvalid()
    {
        using var asked = _broker.Open("chat-1", "g1", Workspace("a"), Command("git diff"));

        Assert.Equal(PatternSaveResult.InvalidPattern, _broker.AllowAndSave("chat-1", asked.Id, ["git diff *", "*"]));
        Assert.Equal(PatternSaveResult.UnknownApproval, _broker.AllowAndSave("chat-2", asked.Id, ["git diff *"]));
        Assert.False(asked.WaitAsync(CancellationToken.None).IsCompleted);
        Assert.Empty(_store.List());
    }

    [Fact]
    public void Store_AllowsNothingAndKeepsAFileItCannotRead()
    {
        var file = Path.Combine(_root, "agent-allow-rules.json");
        Directory.CreateDirectory(_root);
        File.WriteAllText(file, "not json");

        Assert.Empty(_store.List());
        Assert.Null(_store.TryList());
        Assert.False(_store.Add(["ls *"]));
        Assert.Equal("not json", File.ReadAllText(file));
    }

    [Fact]
    public void Store_RemovesAPattern()
    {
        _store.Add(["ls *", "wc *"]);

        Assert.True(_store.Remove("ls *"));
        Assert.Equal(["wc *"], _store.List());
    }
}
