using CliWrap;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Services.Claude;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

/// <summary>Where the files of a turn go, what is left out of them, and how output is split.</summary>
public sealed class AgentClaudeFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("eling-claude-files-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TheFiles_NeverLieInsideTheWorkspace()
    {
        var store = CreateStore();
        using var normal = store.Create(CreateFolder("project"));
        Assert.StartsWith(Path.Combine(_root, "data"), WriteConfig(normal));

        // A chat in the home folder has the Eling data inside its workspace.
        using var nested = store.Create(Path.Combine(_root, "data"));
        Assert.StartsWith(Path.Combine(_root, "fallback"), WriteConfig(nested));
    }

    [LinuxFact]
    public async Task RemoveLeftovers_EndsWhatADeadBackendLeft_AndNeverTheTurnOfAnother()
    {
        using var running = CreateStore().Create(CreateFolder("project"));
        var turns = Path.Combine(_root, "data", "claude-turns");
        var deadName = $"eling-claude-{Guid.NewGuid():N}";
        var dead = CreateFolder(Path.Combine(turns, deadName));
        File.WriteAllText(dead + ".lock", "");
        var deadFallback = CreateFolder(Path.Combine("fallback", $"eling-claude-{Guid.NewGuid():N}"));
        var foreign = CreateFolder(Path.Combine("fallback", "eling-claude-files-other"));
        using var stop = new CancellationTokenSource();
        var leftProcess = StartMarked(deadName, stop.Token);
        var runningProcess = StartMarked(running.Name, stop.Token);
        try
        {
            // Another backend on the same data folder.
            CreateStore().RemoveLeftovers();

            await leftProcess.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(AgentClaudeHost.IsAlive(runningProcess.ProcessId.ToString()));
            Assert.False(Directory.Exists(dead));
            Assert.False(File.Exists(dead + ".lock"));
            Assert.False(Directory.Exists(deadFallback));
            Assert.True(Directory.Exists(foreign));
            Assert.True(File.Exists(WriteConfig(running)));
        }
        finally
        {
            await stop.CancelAsync();
        }

        running.Dispose();
        Assert.Empty(Directory.GetFileSystemEntries(turns));
    }

    [LinuxFact]
    public async Task OnlyAProcessThatCarriesTheMarker_IsEnded()
    {
        using var stop = new CancellationTokenSource();
        var other = StartMarked("another-turn", stop.Token);
        try
        {
            // What a pid leads to when it was given to another program meanwhile.
            Assert.False(ClaudeProcessMarker.KillIfMarked(other.ProcessId, "this-turn", NullLogger.Instance));
            Assert.True(AgentClaudeHost.IsAlive(other.ProcessId.ToString()));
            var group = int.Parse(File.ReadAllText($"/proc/{other.ProcessId}/stat").Split(')')[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries)[2]);
            Assert.True(ClaudeProcessMarker.HasGroupMember(group, "another-turn", NullLogger.Instance));
            Assert.False(ClaudeProcessMarker.HasGroupMember(group, "this-turn", NullLogger.Instance));
            Assert.True(ClaudeProcessMarker.KillIfMarked(other.ProcessId, "another-turn", NullLogger.Instance));
            await other.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await stop.CancelAsync();
        }
    }

    [Fact]
    public async Task TheInstructions_PreferClaudeMd_AreLimited_AndNeverFollowALinkOutside()
    {
        var workspace = CreateFolder("project");
        Assert.Null(await BuildAsync(null));

        File.WriteAllText(Path.Combine(workspace, "AGENTS.md"), "from agents");
        Assert.Contains("from agents", await BuildAsync(null));
        File.WriteAllText(Path.Combine(workspace, "CLAUDE.md"), "from claude");
        var both = await BuildAsync("a memory");
        Assert.Contains("from claude", both);
        Assert.Contains("a memory", both);
        Assert.DoesNotContain("from agents", both);

        File.WriteAllText(Path.Combine(workspace, "CLAUDE.md"), new string('x', ClaudeSystemPrompt.MaxInstructionsLength + 5000));
        var limited = await BuildAsync(null);
        Assert.InRange(limited!.Length, ClaudeSystemPrompt.MaxInstructionsLength, ClaudeSystemPrompt.MaxInstructionsLength + 300);
        Assert.Contains("too long", limited);

        if (!OperatingSystem.IsWindows())
        {
            var outside = Path.Combine(_root, "private.txt");
            File.WriteAllText(outside, "private");
            File.Delete(Path.Combine(workspace, "CLAUDE.md"));
            File.CreateSymbolicLink(Path.Combine(workspace, "CLAUDE.md"), outside);
            Assert.DoesNotContain("private", await BuildAsync(null) ?? string.Empty);
        }

        Task<string?> BuildAsync(string? recalled) => ClaudeSystemPrompt.BuildAsync(workspace, recalled, NullLogger.Instance, CancellationToken.None);
    }

    [Fact]
    public async Task Lines_LongerThanTheLimit_AreDroppedAsAWhole()
    {
        var lines = new List<string>();
        using var output = new MemoryStream("ab\n12345\n123456\n" .Select(c => (byte)c).Concat(new string('z', 40_000).Select(c => (byte)c)).Concat("\n\nlast"u8.ToArray()).ToArray());
        await new ClaudeLineReader(5, NullLogger.Instance).ReadAsync(
            output,
            line =>
            {
                lines.Add(line);
                return Task.CompletedTask;
            },
            CancellationToken.None);
        Assert.Equal(["ab", "12345", "last"], lines);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"type":5}""")]
    [InlineData("""{"type":"assistant","message":"text"}""")]
    [InlineData("""{"type":"assistant","message":{"content":[5,{"type":"tool_use"},{"type":"text"}]}}""")]
    [InlineData("""{"type":"user","message":{"content":"text"}}""")]
    [InlineData("""{"type":"stream_event"}""")]
    [InlineData("""{"type":"system","subtype":"init"}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning"}}""")]
    public void MessagesWithUnexpectedOrMissingParts_AreSkipped(string line) =>
        Assert.Empty(new ClaudeStreamParser(NullLogger.Instance).Parse(line));

    [Fact]
    public void AResultWithoutDetails_StillEndsTheRun_AndAnOddResetTimeIsLeftOut()
    {
        var parser = new ClaudeStreamParser(NullLogger.Instance);
        Assert.False(Assert.IsType<ClaudeRunFinished>(Assert.Single(parser.Parse("""{"type":"result"}"""))).IsError);
        var limit = Assert.Single(parser.Parse("""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":99999999999999}}"""));
        Assert.Null(Assert.IsType<ClaudeLimitReached>(limit).ResetsAt);
    }

    [Fact]
    public async Task TheErrorOutput_IsSearchedAcrossReads()
    {
        var scanner = new ClaudeErrorScanner("No conversation found", 64 * 1024);
        using var output = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string(' ', 4090) + "No conversation found with"));
        await scanner.ReadAsync(output, CancellationToken.None);
        Assert.True(scanner.IsFound);
        Assert.Equal(4116, scanner.Length);
    }

    private ClaudeTurnFileStore CreateStore() =>
        new(CreateFolder("data"), CreateFolder("fallback"), NullLogger<ClaudeTurnFileStore>.Instance);

    private string CreateFolder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private static CommandTask<CommandResult> StartMarked(string turnName, CancellationToken ct) =>
        Cli.Wrap("sleep").WithArguments("300")
            .WithEnvironmentVariables(environment => environment.Set(ClaudeProcessMarker.VariableName, turnName))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);

    private static string WriteConfig(ClaudeTurnFiles files) => files.WritePermissionConfig(new Uri("http://127.0.0.1:1/"), "secret");
}
