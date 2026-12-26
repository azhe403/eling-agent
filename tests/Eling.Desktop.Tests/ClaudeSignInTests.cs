using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Sign in button of a Claude Code row, and the command that replaces it where no terminal can be opened.</summary>
public sealed class ClaudeSignInTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("claude-sign-in-").FullName;
    private readonly ProviderTestBackend _backend = new() { IsClaudeCodeEnabled = true };
    private readonly FakeTerminal _terminal = new();

    private sealed class FakeTerminal : ITerminalLauncher
    {
        public List<string> Scripts { get; } = [];
        public string? Failure { get; set; }

        public Task<string?> StartAsync(string script)
        {
            Scripts.Add(script);
            return Task.FromResult(Failure);
        }
    }

    public ClaudeSignInTests() => _backend.Add("c", "Claude Code", "claude-code");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string CreateProgram()
    {
        var program = Path.Combine(_folder, "claude");
        File.WriteAllText(program, "");
        return program;
    }

    private static string NotSignedIn(string path) =>
        $$"""{"state":"not_signed_in","message":"x","path":{{System.Text.Json.JsonSerializer.Serialize(path)}}}""";

    private async Task<ChatProvidersViewModel> LoadAsync(string status, bool isOnThisComputer = true)
    {
        _backend.Statuses["c"] = status;
        var list = new ChatProvidersViewModel(_backend.CreateApi(), NullLogger.Instance, _terminal, isOnThisComputer);
        await list.Load();
        for (var i = 0; list.Rows.Any(row => row.StatusText == "Checking…"); i++)
        {
            Assert.True(i < 1000, "The status did not arrive.");
            await Task.Delay(10);
        }

        return list;
    }

    private int StatusChecks => _backend.Count("GET /api/agent/provider/profiles/c/status");

    [Theory]
    [InlineData("not_signed_in", true, true)]
    [InlineData("not_signed_in", false, false)]
    [InlineData("not_installed", true, false)]
    [InlineData("ok", true, false)]
    [InlineData("error", true, false)]
    public async Task Button_DependsOnTheState_AndTheComputer(string state, bool isOnThisComputer, bool expected)
    {
        var signIn = (await LoadAsync($$"""{"state":"{{state}}","message":"x"}""", isOnThisComputer)).Rows[0].SignIn;

        Assert.Equal(expected, signIn.CanRun);
        Assert.Equal("Opens a terminal on this computer", signIn.TerminalText);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("http://127.0.0.1:4317", true)]
    [InlineData("http://localhost:4317", true)]
    [InlineData("http://[::1]:4317", true)]
    [InlineData("http://192.168.1.10:4317", false)]
    [InlineData("http://127.0.0.1.example.com", false)]
    [InlineData("http://localhost.example.com", false)]
    [InlineData("nonsense", false)]
    public void Instance_IsOnThisComputer_WhenBuiltInOrLoopback(string? url, bool expected) =>
        Assert.Equal(expected, new ElingInstance("i", "Instance", url).IsOnThisComputer);

    [Fact]
    public async Task RemoteInstance_ShowsTheCommandForThatMachine()
    {
        var unix = (await LoadAsync(NotSignedIn("/home/o'neil/$x/claude"), isOnThisComputer: false)).Rows[0];
        Assert.Equal(@"'/home/o'\''neil/$x/claude' auth login", Assert.Single(unix.SignIn.Commands).Text);
        Assert.Contains("on the machine this instance runs on", unix.StatusHelp);

        var windows = (await LoadAsync(NotSignedIn(@"C:\Users\O'Neil\claude.exe"), isOnThisComputer: false)).Rows[0];
        Assert.Equal(@"& 'C:\Users\O''Neil\claude.exe' auth login", Assert.Single(windows.SignIn.Commands).Text);

        await windows.SignIn.Run();
        Assert.Empty(_terminal.Scripts);
    }

    [Fact]
    public async Task AfterTheButton_EachActivationChecksOnce_UntilTheStatusIsOk()
    {
        var program = CreateProgram();
        var list = await LoadAsync(NotSignedIn(program));
        var row = list.Rows[0];
        await list.CheckAfterTerminalAsync();
        Assert.Equal(1, StatusChecks);

        await row.SignIn.Run();

        Assert.Equal(ClaudeSignInScript.Create(program, OperatingSystem.IsWindows()), Assert.Single(_terminal.Scripts));
        Assert.Equal("Waiting for the terminal…", row.SignIn.TerminalText);
        Assert.Empty(row.SignIn.Commands);
        Assert.Equal(1, StatusChecks);

        await list.CheckAfterTerminalAsync();
        Assert.Equal(2, StatusChecks);
        Assert.True(row.SignIn.IsWaiting);

        _backend.Statuses["c"] = """{"state":"ok","message":"x"}""";
        await list.CheckAfterTerminalAsync();
        await list.CheckAfterTerminalAsync();

        Assert.Equal(3, StatusChecks);
        Assert.False(row.SignIn.IsWaiting);
        Assert.False(row.HasStatusHelp);
    }

    [Fact]
    public async Task ACheckThatFails_KeepsWaiting_AndTheRowStaysInPlace()
    {
        var list = await LoadAsync(NotSignedIn(CreateProgram()));
        var row = list.Rows[0];
        await row.SignIn.Run();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.Delay = _ => gate.Task;
        _backend.Override = (_, _) => ProviderTestBackend.Failure(System.Net.HttpStatusCode.InternalServerError, "no");

        var check = list.CheckAfterTerminalAsync();
        Assert.True(row.HasStatusHelp);
        gate.SetResult();
        await check;

        Assert.True(row.SignIn.IsWaiting);
        _backend.Override = null;
        await list.CheckAfterTerminalAsync();
        Assert.True(row.SignIn.CanRun);
    }

    [Fact]
    public async Task WhenNoTerminalOpens_TheCommandAndTheReasonAppear()
    {
        _terminal.Failure = "No terminal program was found on this computer.";
        var program = CreateProgram();
        var list = await LoadAsync(NotSignedIn(program));
        var signIn = list.Rows[0].SignIn;

        await signIn.Run();

        Assert.False(signIn.IsWaiting);
        Assert.True(signIn.Problem.IsError);
        Assert.StartsWith(_terminal.Failure, signIn.Problem.Text);
        Assert.Contains(program, Assert.Single(signIn.Commands).Text);
        await list.CheckAfterTerminalAsync();
        Assert.Equal(1, StatusChecks);

        await list.Rows[0].CheckAgain();
        Assert.Single(signIn.Commands);
        _terminal.Failure = null;
        await signIn.Run();
        Assert.Empty(signIn.Commands);
        Assert.False(signIn.Problem.IsError);
    }

    [Theory]
    [InlineData("/nowhere/claude")]
    [InlineData("claude")]
    [InlineData("/bin/sh")]
    [InlineData("")]
    public async Task SignIn_StartsOnlyAClaudeProgramOfThisComputer(string path)
    {
        var signIn = (await LoadAsync(NotSignedIn(path))).Rows[0].SignIn;

        await signIn.Run();

        Assert.Empty(_terminal.Scripts);
        Assert.True(signIn.Problem.IsError);
        Assert.EndsWith("auth login", Assert.Single(signIn.Commands).Text);
    }
}
