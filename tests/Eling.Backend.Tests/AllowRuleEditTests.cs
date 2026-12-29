using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

public sealed class AllowRuleEditTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "allow-edit-tests", Guid.NewGuid().ToString("N"));
    private readonly AllowRuleStore _store;
    private readonly AgentApprovalBroker _broker;

    public AllowRuleEditTests()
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
    public void Replace_ChangesOnlyTheNamedPattern()
    {
        _store.Add(["git status *", "ls *"]);

        Assert.Equal(PatternEditResult.Edited, _store.Replace("git status *", "git diff *"));
        Assert.Equal(["git diff *", "ls *"], _store.List());
    }

    [Theory]
    [InlineData("*")]
    [InlineData("git status; rm -rf x")]
    [InlineData("* *")]
    public void Replace_AnInvalidNewPattern_KeepsTheOldOne(string replacement)
    {
        _store.Add(["ls *"]);

        Assert.Equal(PatternEditResult.InvalidPattern, _store.Replace("ls *", replacement));
        Assert.Equal(["ls *"], _store.List());
    }

    [Fact]
    public void Replace_AnUnknownPattern_ChangesNothing()
    {
        _store.Add(["ls *"]);

        Assert.Equal(PatternEditResult.NotFound, _store.Replace("cat *", "wc *"));
        Assert.Equal(["ls *"], _store.List());
    }

    [Fact]
    public void Replace_ToAPatternAlreadySaved_KeepsOneCopy()
    {
        _store.Add(["ls *", "cat *"]);

        Assert.Equal(PatternEditResult.Edited, _store.Replace("cat *", "ls *"));
        Assert.Equal(["ls *"], _store.List());
    }

    [Fact]
    public void Replace_AnUnreadableFile_IsNotSavedAndNotOverwritten()
    {
        var file = Path.Combine(_root, "agent-allow-rules.json");
        Directory.CreateDirectory(_root);
        File.WriteAllText(file, "not json");

        Assert.Equal(PatternEditResult.NotSaved, _store.Replace("ls *", "wc *"));
        Assert.Equal("not json", File.ReadAllText(file));
    }

    [Fact]
    public async Task AddPatterns_ReleasesTheWaitingCallsTheyCoverInEveryWorkspace()
    {
        using var inThisChat = _broker.Open("chat-1", "g1", Workspace("a"), Command("git diff --stat"));
        using var inOtherWorkspace = _broker.Open("chat-2", "g2", Workspace("b"), Command("git diff"));
        using var notCovered = _broker.Open("chat-3", "g3", Workspace("a"), Command("rm -rf x"));

        Assert.Equal(PatternSaveResult.Saved, _broker.AddPatterns(["git diff *"]));

        Assert.Equal(ApprovalDecision.Allow, (await inThisChat.WaitAsync(CancellationToken.None)).Decision);
        Assert.Equal(ApprovalDecision.Allow, (await inOtherWorkspace.WaitAsync(CancellationToken.None)).Decision);
        Assert.False(notCovered.WaitAsync(CancellationToken.None).IsCompleted);
    }

    [Fact]
    public void AddPatterns_AnInvalidPattern_SavesAndReleasesNothing()
    {
        using var waiting = _broker.Open("chat-1", "g1", Workspace("a"), Command("git diff"));

        Assert.Equal(PatternSaveResult.InvalidPattern, _broker.AddPatterns(["git diff *", "*"]));

        Assert.False(waiting.WaitAsync(CancellationToken.None).IsCompleted);
        Assert.Empty(_store.List());
    }

    [Fact]
    public async Task EditPattern_ReleasesTheWaitingCallsTheNewPatternCovers()
    {
        _store.Add(["git log *"]);
        using var waiting = _broker.Open("chat-1", "g1", Workspace("a"), Command("git diff"));

        Assert.Equal(PatternEditResult.Edited, _broker.EditPattern("git log *", "git diff *"));

        Assert.Equal(ApprovalDecision.Allow, (await waiting.WaitAsync(CancellationToken.None)).Decision);
        Assert.Equal(["git diff *"], _store.List());
    }

    [Fact]
    public void EditPattern_AnInvalidReplacement_ReleasesNothing()
    {
        _store.Add(["git log *"]);
        using var waiting = _broker.Open("chat-1", "g1", Workspace("a"), Command("git diff"));

        Assert.Equal(PatternEditResult.InvalidPattern, _broker.EditPattern("git log *", "git diff; rm x"));

        Assert.False(waiting.WaitAsync(CancellationToken.None).IsCompleted);
        Assert.Equal(["git log *"], _store.List());
    }
}
