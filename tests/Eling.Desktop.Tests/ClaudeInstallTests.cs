using System.Net;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>Installing Claude Code through the backend: starting it, following it, and what the row says at the end.</summary>
public sealed class ClaudeInstallTests
{
    private const string Route = "/api/agent/provider/claude-code/install";

    private readonly ProviderTestBackend _backend = new() { IsClaudeCodeEnabled = true };

    /// <summary>Each release lets the page look once more.</summary>
    private readonly SemaphoreSlim _ticks = new(0);

    public ClaudeInstallTests()
    {
        _backend.Add("c", "Claude Code", "claude-code");
        _backend.Statuses["c"] = """{"state":"not_installed","message":"x"}""";
    }

    private static string State(string state, string message = "", string output = "") =>
        $$"""{"state":"{{state}}","message":"{{message}}","output":"{{output}}"}""";

    private int Looks => _backend.Count($"GET {Route}");

    private async Task<ChatProvidersViewModel> LoadAsync(bool isOnThisComputer = false)
    {
        var list = new ChatProvidersViewModel(_backend.CreateApi(), NullLogger.Instance, null, isOnThisComputer, () => _ticks.WaitAsync()) { IsShown = true };
        list.Install.InstanceName = "Office PC";
        var looks = Looks;
        await list.Load();
        await WaitAsync(() => list.Rows.All(row => row.StatusText != "Checking…"));
        if (list.Rows.Any(row => row is { IsClaudeCode: true, IsUsable: true })) await WaitAsync(() => Looks > looks);
        await Task.Delay(30);
        return list;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 1000, "The expected state was not reached.");
            await Task.Delay(10);
        }
    }

    [Theory]
    [InlineData("not_installed", null, true)]
    [InlineData("not_installed", "/opt/claude", false)]
    [InlineData("not_signed_in", null, false)]
    [InlineData("ok", null, false)]
    [InlineData("error", null, false)]
    public async Task Button_IsOfferedOnEveryInstance_UnlessAPathIsSet(string state, string? programPath, bool expected)
    {
        _backend.Statuses["c"] = $$"""{"state":"{{state}}","message":"x"}""";
        _backend.Profiles[0]["programPath"] = programPath;

        foreach (var isOnThisComputer in new[] { true, false })
        {
            Assert.Equal(expected, (await LoadAsync(isOnThisComputer)).Rows[0].IsInstallOffered);
        }
    }

    [Fact]
    public async Task ClaudeCodeTurnedOff_OffersNothing_AndAsksNothing()
    {
        _backend.IsClaudeCodeEnabled = false;

        var list = await LoadAsync();

        Assert.False(list.Rows[0].IsInstallOffered);
        Assert.Equal(0, Looks);
    }

    [Fact]
    public async Task Install_IsFollowed_AndTheStatusIsCheckedAtTheEnd()
    {
        var list = await LoadAsync();
        var install = list.Install;
        Assert.Equal("Install", install.ButtonText);
        Assert.Equal("Installs Claude Code on Office PC", install.HintText);

        var run = install.Start();
        await WaitAsync(() => _backend.Count($"POST {Route}") == 1 && install.IsRunning);
        // The backend refuses a request without a JSON body.
        Assert.Contains($"POST {Route} {{}}", _backend.Requests);
        Assert.False(install.CanStart);
        Assert.Equal("Installing Claude Code on Office PC…", install.HintText);

        _backend.InstallState = State("running", "Downloading", "line 1");
        _ticks.Release();
        await WaitAsync(() => install.Output == "line 1");
        Assert.Equal("Downloading", install.HintText);
        Assert.False(install.IsOutputShown);
        install.ToggleDetails();
        Assert.True(install.IsOutputShown);
        Assert.Equal(2, Looks);

        _backend.InstallState = State("succeeded", "Claude Code 2.1.358 was installed.");
        _backend.Statuses["c"] = """{"state":"not_signed_in","message":"x","path":"/home/u/.local/bin/claude"}""";
        _ticks.Release();
        await run;

        Assert.Equal("Not signed in", list.Rows[0].StatusText);
        Assert.False(list.Rows[0].IsInstallOffered);
        Assert.Equal("Claude Code 2.1.358 was installed.", list.Rows[0].RowMessage.Text);
        Assert.Equal(3, Looks);
    }

    [Fact]
    public async Task AFailure_ShowsItsMessage_AndCanBeTriedAgain()
    {
        _backend.InstallState = State("failed", "curl could not reach claude.ai.", "error 6");
        var list = await LoadAsync();
        var install = list.Install;

        Assert.Equal("Try again", install.ButtonText);
        Assert.True(install.Message.IsError);
        Assert.Equal("curl could not reach claude.ai.", install.Message.Text);
        Assert.True(install.HasOutput);

        _ = install.Start();
        await WaitAsync(() => _backend.Count($"POST {Route}") == 1);

        Assert.True(install.IsRunning);
        Assert.False(install.Message.HasText);
        Assert.False(install.HasOutput);
    }

    [Fact]
    public async Task ARefusedStart_SaysWhy()
    {
        var install = (await LoadAsync()).Install;
        _backend.Override = (call, _) => call == $"POST {Route}" ? ProviderTestBackend.Failure(HttpStatusCode.BadRequest, "Claude Code is turned off.") : null;

        await install.Start();

        Assert.False(install.IsRunning);
        Assert.Contains("Claude Code is turned off.", install.Message.Text);
        Assert.Equal("Try again", install.ButtonText);
    }

    [Fact]
    public async Task ARunningInstallation_IsPickedUp_AndAHiddenPageStopsAsking()
    {
        _backend.InstallState = State("running");
        var list = await LoadAsync();
        await WaitAsync(() => list.Install.IsRunning);
        _ticks.Release();
        await WaitAsync(() => Looks == 2);

        list.IsShown = false;
        _ticks.Release(1);
        await Task.Delay(100);
        Assert.Equal(2, Looks);

        list.IsShown = true;
        _ticks.Release();
        await WaitAsync(() => Looks >= 3);
        Assert.Equal(0, _backend.Count($"POST {Route}"));
    }

    [Fact]
    public async Task ALookThatFails_DoesNotEndIt()
    {
        _backend.InstallState = State("running");
        var install = (await LoadAsync()).Install;
        await WaitAsync(() => install.IsRunning);
        _backend.Override = (_, _) => ProviderTestBackend.Failure(HttpStatusCode.InternalServerError, "no");
        _ticks.Release();
        await WaitAsync(() => install.Message.IsError);
        Assert.True(install.IsRunning);

        _backend.Override = null;
        _ticks.Release();
        await WaitAsync(() => !install.Message.HasText);
        Assert.True(install.IsRunning);
    }

    [Fact]
    public async Task ABackendThatForgotIt_IsNotTakenForSuccess()
    {
        _backend.InstallState = State("running");
        var list = await LoadAsync();
        await WaitAsync(() => list.Install.IsRunning);

        _backend.InstallState = State("idle");
        _ticks.Release();
        await WaitAsync(() => !list.Install.IsRunning);

        Assert.Contains("was restarted", list.Install.Message.Text);
        Assert.False(list.Rows[0].RowMessage.HasText);
        await WaitAsync(() => _backend.Count("GET /api/agent/provider/profiles/c/status") == 2);
    }

    [Fact]
    public async Task AnOlderBackend_GetsTheCommandsInstead()
    {
        _backend.InstallState = null;

        var install = (await LoadAsync()).Install;
        await WaitAsync(() => !install.CanStart);

        Assert.Equal(
            ["curl -fsSL https://claude.ai/install.sh | bash", "irm https://claude.ai/install.ps1 | iex"],
            install.Commands.Select(command => command.Text));
        Assert.Contains("Office PC", install.HintText);
        Assert.False(install.Message.HasText);
    }
}
