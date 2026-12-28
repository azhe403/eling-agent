using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;
using Eling.Backend.Judging;
using Eling.Core.Memory;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The Claude Code judge runs the program with every source of context switched off. These tests
/// pin the command line and the answer parsing, and that a recall summary never starts the program.
/// </summary>
public sealed class ClaudeCodeJudgeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-judge-cc-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    [Fact]
    public void Arguments_SwitchOffToolsMcpSettingsSessionsAndSlashCommands()
    {
        var args = ClaudeCodeJudgeArguments.Build("claude-haiku-5-5", "system");

        Assert.Equal("json", ValueAfter(args, "--output-format"));
        Assert.Equal("", ValueAfter(args, "--tools"));
        Assert.Equal("", ValueAfter(args, "--setting-sources"));
        Assert.Contains("--strict-mcp-config", args);
        Assert.Contains("--disable-slash-commands", args);
        Assert.Contains("--no-session-persistence", args);
        Assert.Equal("system", ValueAfter(args, "--system-prompt"));
    }

    [Fact]
    public void Arguments_NeverUseBare_BecauseItWouldBlockTheSubscriptionSignIn()
    {
        Assert.DoesNotContain("--bare", ClaudeCodeJudgeArguments.Build("claude-haiku-5-5", "system"));
    }

    [Fact]
    public void Arguments_RefuseAModelThatReadsAsAFlag()
    {
        Assert.Throws<ArgumentException>(() => ClaudeCodeJudgeArguments.Build("--dangerously-skip-permissions", "system"));
    }

    [Fact]
    public void ParseAnswer_ReadsTheStructuredOutput()
    {
        const string output = """
            {"is_error":false,"result":"ignored","structured_output":{"relation":"unrelated","confidence":0.9,"reason":"r","target":"none"}}
            """;

        var answer = ClaudeCodeJudgeCall.ParseAnswer(output);

        Assert.Contains("\"relation\":\"unrelated\"", answer);
    }

    [Fact]
    public void ParseAnswer_FallsBackToTheResultText()
    {
        var answer = ClaudeCodeJudgeCall.ParseAnswer("""{"is_error":false,"result":"{\"relation\":\"identical\"}"}""");

        Assert.Equal("{\"relation\":\"identical\"}", answer);
    }

    [Fact]
    public void ParseAnswer_AnErrorEnvelope_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => ClaudeCodeJudgeCall.ParseAnswer("""{"is_error":true,"result":"boom"}"""));
    }

    [Fact]
    public async Task RecallSummary_WithAClaudeCodeProvider_DoesNotStartTheProgram()
    {
        Directory.CreateDirectory(_root);
        var providers = new ProviderStore(_root, NullLogger<ProviderStore>.Instance);
        var id = providers.Create(new CreateProviderProfileRequest(Name: "Claude", Kind: ProviderKindWire.ClaudeCode, Enabled: true)).Id.Value;
        var store = new SemanticJudgeStore(new UserScope(_root), providers, NullLogger<SemanticJudgeStore>.Instance);
        store.Update(enabled: true, providerId: id, model: "claude-haiku-5-5");

        // No Claude Code call object is given: a started program would have to be the one path that works.
        var judge = new ProviderSemanticJudge(store, NullLogger<ProviderSemanticJudge>.Instance);
        var summary = await judge.SummarizeAsync([new Memory(MemoryType.Fact, "A stored fact.")], CancellationToken.None);

        Assert.Empty(summary.Paragraphs);
    }

    private static string? ValueAfter(IReadOnlyList<string> args, string flag)
    {
        var index = args.ToList().IndexOf(flag);
        return index < 0 || index + 1 >= args.Count ? null : args[index + 1];
    }
}
