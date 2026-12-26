using System.Net;
using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Dtos;
using Eling.Backend.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Tests;

/// <summary>
/// Installs with a stub: the first curl in the search path is a script that saves the installer of the
/// test, so the real one is never downloaded, and the home folder is a temporary one.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentClaudeInstallTests : IAsyncDisposable
{
    private const string PutProgram = "mkdir -p \"$HOME/.local/bin\"; echo '#!/bin/sh' > \"$HOME/.local/bin/claude\"; chmod +x \"$HOME/.local/bin/claude\"\n";

    private readonly string _dir = Directory.CreateTempSubdirectory("eling-install-").FullName;
    private readonly AgentLogCapture _logs = new();
    private readonly LoggerFactory _loggers = new();
    private readonly List<ClaudeCodeInstaller> _installers = [];
    private readonly string _home;
    private readonly string _tools;
    private string _pathVariable;

    public AgentClaudeInstallTests()
    {
        _loggers.AddProvider(_logs);
        _home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;
        _tools = Directory.CreateDirectory(Path.Combine(_dir, "tools")).FullName;
        _pathVariable = _tools + ":/usr/bin:/bin";
    }

    [UnixFact]
    public async Task ASuccessfulInstall_UsesTheOfficialAddress_AndIsFoundAfterwards()
    {
        SetInstaller("""
            printf '\033[32mInstalling to %s/.local\033[0m\n' "$HOME"
            echo problem >&2
            if read -r answer; then echo "got an answer"; else echo "no input"; fi
            env > "$HOME/env"; pwd > "$HOME/folder"; ls -ld . > "$HOME/mode"
            """ + "\n" + PutProgram);
        var previous = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        ClaudeInstallView result;
        try
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "inherited-key");
            result = await InstallAsync(NewInstaller());
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previous);
        }

        Assert.Equal("succeeded", result.State);
        Assert.Contains("sign", result.Message);
        Assert.Equal("Installing to ~/.local\nproblem\nno input", result.Output);
        Assert.Contains("https://claude.ai/install.sh", ReadHome("curl-arguments"));
        Assert.DoesNotContain("inherited-key", ReadHome("env"));
        Assert.StartsWith("drwx------", ReadHome("mode"));
        Assert.False(Directory.Exists(ReadHome("folder").Trim()));

        Assert.Contains("state=succeeded", _logs.Text);
        Assert.Contains("exitCode=0", _logs.Text);
        Assert.DoesNotContain("Installing to", _logs.Text);
        Assert.DoesNotContain(_home, _logs.Text);
    }

    [UnixFact]
    public async Task AFailure_IsReported_AndCanBeTriedAgain()
    {
        var installer = NewInstaller();
        Assert.Equal("idle", installer.Read().State);

        SetInstaller("echo no space left; exit 7");
        var failed = await InstallAsync(installer);
        Assert.Equal("failed", failed.State);
        Assert.Contains("exit code 7", failed.Message);
        Assert.Equal("no space left", failed.Output);

        // The installer says it worked, but the program is not where it belongs.
        SetInstaller("echo done");
        var lost = await InstallAsync(installer);
        Assert.Equal("failed", lost.State);
        Assert.Contains("~/.local/bin/claude", lost.Message);
        Assert.Equal("done", lost.Output);

        SetInstaller(PutProgram);
        Assert.Equal("succeeded", (await InstallAsync(installer)).State);
    }

    [UnixFact]
    public async Task ADownloadThatBreaksOff_IsNotRun()
    {
        SetInstaller(PutProgram, curlExitCode: 18);

        var result = await InstallAsync(NewInstaller());

        Assert.Equal("failed", result.State);
        Assert.Contains("exit code 18", result.Message);
        Assert.Empty(Directory.GetDirectories(_home));
    }

    [UnixFact]
    public async Task AMissingTool_IsNamed_AndNothingRuns()
    {
        _pathVariable = _tools;
        var both = await InstallAsync(NewInstaller());
        Assert.Equal("failed", both.State);
        Assert.Contains("bash and curl", both.Message);

        File.CreateSymbolicLink(Path.Combine(_tools, "bash"), "/bin/bash");
        var one = await InstallAsync(NewInstaller());
        Assert.Contains("needs curl", one.Message);
        Assert.Empty(one.Output);
    }

    [UnixFact]
    public async Task ASecondStart_ReturnsTheRunningInstall()
    {
        SetInstaller("echo x >> \"$HOME/runs\"; until [ -e \"$HOME/go\" ]; do sleep 0.05; done\n" + PutProgram);
        var installer = NewInstaller();
        Assert.Equal("running", installer.Start().State);
        await WaitForAsync("runs");
        Assert.Equal("running", installer.Start().State);

        File.WriteAllText(Path.Combine(_home, "go"), "");
        Assert.Equal("succeeded", (await WaitAsync(installer)).State);
        Assert.Equal("x\n", ReadHome("runs"));
    }

    [UnixFact]
    public async Task TheTimeLimit_EndsTheInstallerAndItsChildren()
    {
        SetInstaller("echo begun; sleep 300 & echo $! > \"$HOME/child\"; wait");

        var result = await InstallAsync(NewInstaller(TimeSpan.FromSeconds(2)));

        Assert.Equal("failed", result.State);
        Assert.Contains("took longer", result.Message);
        Assert.Equal("begun", result.Output);
        await AssertEndedAsync(ReadHome("child"));
    }

    [UnixFact]
    public async Task ClosingTheBackend_EndsTheInstallerAndItsChildren()
    {
        SetInstaller("sleep 300 & echo $! > \"$HOME/child\"; wait");
        var installer = NewInstaller();
        installer.Start();
        var child = await WaitForAsync("child");

        await installer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        await AssertEndedAsync(child);
        Assert.Equal("failed", installer.Read().State);
        Assert.Contains("closing", installer.Read().Message);
        Assert.Equal("failed", installer.Start().State);
    }

    [UnixFact]
    public async Task AChildThatStays_IsEnded_AndDoesNotHideTheResult()
    {
        SetInstaller(PutProgram + "sleep 300 & echo $! > \"$HOME/child\"");

        var result = await InstallAsync(NewInstaller());

        Assert.Equal("succeeded", result.State);
        await AssertEndedAsync(ReadHome("child"));
    }

    [Fact]
    public void TheOutput_IsPlainAndBounded()
    {
        // A user whose name begins with the same letters is another one.
        var home = Path.Combine(_dir, "ann");
        var output = new ClaudeInstallOutput(home + Path.DirectorySeparatorChar);
        output.Append($"\u001b[1;31mred\u001b[0m \u001b]0;title\u0007a\u0000b\r\n 10%\r 50%\r100%\r\n{home}|{home}a|({home}/x)\u001b[2");
        output.Append("K end");
        Assert.Equal($"red ab\n100%\n~|{home}a|(~/x) end", output.Read());

        for (var line = 0; line < 20_000; line++)
        {
            output.Append($"\u001b[32m{home} line {line}\u001b[0m\n");
        }

        var tail = output.Read();
        Assert.InRange(tail.Length, 1000, ClaudeInstallOutput.MaxLength);
        Assert.StartsWith("~ line ", tail);
        Assert.EndsWith("line 19999", tail);
        Assert.DoesNotContain("ann", tail);
    }

    [Fact]
    public void TheWindowsCommand_IsFixed_AndStopsAtErrors()
    {
        var command = ClaudeInstallCommand.ForWindows("system");

        Assert.EndsWith("powershell.exe", command.ProgramPath);
        Assert.Contains("-NonInteractive", command.Arguments);
        Assert.StartsWith("$ErrorActionPreference = 'Stop';", command.Arguments[^1]);
        Assert.Contains("'https://claude.ai/install.ps1'", command.Arguments[^1]);
    }

    [UnixFact]
    public async Task TheRoutes_RefuseWhatAWebPageCanSend_AndNeedAProvider()
    {
        SetInstaller("echo x >> \"$HOME/runs\"\n" + PutProgram);
        var store = new ProviderStore(Path.Combine(_dir, "data"), _loggers.CreateLogger<ProviderStore>());
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store).AddSingleton(NewInstaller());
        await using var app = builder.Build();
        app.MapClaudeInstallEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, "application/json"));
        store.Create(new CreateProviderProfileRequest("Claude", "claude-code"));
        foreach (var type in new[] { null, "text/plain", "application/x-www-form-urlencoded", "multipart/form-data" })
        {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, await PostAsync(client, type));
        }

        Assert.Equal("idle", await StateAsync(client));
        Assert.Equal(HttpStatusCode.Accepted, await PostAsync(client, "application/json"));
        await WaitAsync(_installers[0]);
        Assert.Equal("succeeded", await StateAsync(client));
        Assert.Equal("x\n", ReadHome("runs"));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var installer in _installers)
        {
            await installer.DisposeAsync();
        }

        _loggers.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private ClaudeCodeInstaller NewInstaller(TimeSpan? limit = null)
    {
        var data = Path.Combine(_dir, "data");
        var installer = new ClaudeCodeInstaller(
            new ClaudeCodeLocator(() => _pathVariable, () => _home),
            new ClaudeTurnFileStore(data, data, _loggers.CreateLogger<ClaudeTurnFileStore>()),
            _loggers.CreateLogger<ClaudeCodeInstaller>())
        {
            TimeLimit = limit ?? TimeSpan.FromSeconds(30)
        };
        _installers.Add(installer);
        return installer;
    }

    /// <summary>The file is always written, like a download that breaks off leaves one.</summary>
    private void SetInstaller(string script, int curlExitCode = 0)
    {
        File.WriteAllText(Path.Combine(_tools, "installer"), script.ReplaceLineEndings("\n"));
        var curl = Path.Combine(_tools, "curl");
        File.WriteAllText(curl, $"#!/bin/sh\necho \"$@\" > \"$HOME/curl-arguments\"\ncp '{_tools}/installer' install.sh\nexit {curlExitCode}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(curl, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static Task<ClaudeInstallView> InstallAsync(ClaudeCodeInstaller installer)
    {
        installer.Start();
        return WaitAsync(installer);
    }

    private static async Task<ClaudeInstallView> WaitAsync(ClaudeCodeInstaller installer)
    {
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            if (installer.Read() is { State: not "running" } result)
            {
                return result;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The installation did not end.");
    }

    private string ReadHome(string name) => File.ReadAllText(Path.Combine(_home, name));

    private async Task<string> WaitForAsync(string name)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (File.Exists(Path.Combine(_home, name)) && ReadHome(name) is { } content && content.EndsWith('\n'))
            {
                return content;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"The installer did not write {name}.");
    }

    private static async Task AssertEndedAsync(string pid)
    {
        for (var attempt = 0; attempt < 100 && AgentClaudeHost.IsAlive(pid); attempt++)
        {
            await Task.Delay(20);
        }

        Assert.False(AgentClaudeHost.IsAlive(pid));
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string? contentType)
    {
        using var content = contentType is null ? null : new StringContent("{}", Encoding.UTF8, contentType);
        using var response = await client.PostAsync(ClaudeInstallEndpoints.Path, content);
        return response.StatusCode;
    }

    private static async Task<string?> StateAsync(HttpClient client)
    {
        using var json = JsonDocument.Parse(await client.GetStringAsync(ClaudeInstallEndpoints.Path));
        return json.RootElement.GetProperty("state").GetString();
    }
}
