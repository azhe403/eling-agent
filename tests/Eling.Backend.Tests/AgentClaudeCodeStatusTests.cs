using System.Text.Json;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

[Collection(ElingDataDirCollection.Name)]
public sealed class AgentClaudeCodeStatusTests : IDisposable
{
    private static readonly string ProgramName = OperatingSystem.IsWindows() ? "claude.exe" : "claude";

    private readonly string _dir = Directory.CreateTempSubdirectory("eling-claude-").FullName;
    private readonly AgentFakeClaudeProcess _process = new();

    [Fact]
    public async Task SignedIn_ReturnsStateVersionAndPath_AndNothingAboutTheAccount()
    {
        var program = CreateProgram("bin");

        var status = await ReadAsync(program);

        Assert.Equal("ok", status.State);
        Assert.Equal("2.1.358", status.Version);
        Assert.Equal(program, status.Path);
        Assert.Equal([$"{program} --version", $"{program} auth status"], _process.Commands);
        var json = JsonSerializer.Serialize(status);
        Assert.DoesNotContain("example", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(1, """{"loggedIn":false}""", "not_signed_in")]
    [InlineData(1, """{"loggedIn":true,"email":"person@example.test"}""", "error")]
    [InlineData(0, """{"other":1}""", "error")]
    [InlineData(0, "[]", "error")]
    [InlineData(1, "Error for person@example.test", "error")]
    [InlineData(0, "", "error")]
    public async Task OtherSignInAnswers_AreClassified(int exitCode, string output, string expected)
    {
        _process.OnAuthStatus = () => new ClaudeCodeOutput(exitCode, output);

        var status = await ReadAsync(CreateProgram("bin"));

        Assert.Equal(expected, status.State);
        Assert.Equal("2.1.358", status.Version);
        Assert.DoesNotContain("example", JsonSerializer.Serialize(status));
    }

    [Theory]
    [InlineData(0, "hello person@example.test")]
    [InlineData(1, "2.1.358")]
    [InlineData(0, "2.1.358person@example.test")]
    public async Task AProgramThatIsNotClaudeCode_IsAnError_AndIsNotAskedFurther(int exitCode, string output)
    {
        _process.OnVersion = () => new ClaudeCodeOutput(exitCode, output);

        var status = await ReadAsync(CreateProgram("bin"));

        Assert.Equal("error", status.State);
        Assert.Null(status.Version);
        Assert.Single(_process.Commands);
        Assert.DoesNotContain("example", JsonSerializer.Serialize(status));
    }

    [Fact]
    public async Task ATimeoutOrAFailedStart_IsAnError()
    {
        var program = CreateProgram("bin");
        _process.OnAuthStatus = () => throw new TimeoutException();
        Assert.Contains("in time", (await ReadAsync(program)).Message);
        _process.OnVersion = () => throw new IOException("person@example.test");
        var status = await ReadAsync(program);
        Assert.Equal("error", status.State);
        Assert.DoesNotContain("example", status.Message);
    }

    [Fact]
    public async Task WhileSwitchedOff_NothingIsStarted()
    {
        var status = await NewReader().ReadAsync(false, CreateProgram("bin"), CancellationToken.None);

        Assert.Equal("not_configured", status.State);
        Assert.Contains("switched off", status.Message);
        Assert.Null(status.Path);
        Assert.Empty(_process.Commands);
    }

    [Fact]
    public async Task AnUnusablePath_IsNotInstalled_WithoutFallingBackToTheSearch()
    {
        var found = CreateProgram("bin");
        var other = Path.Combine(_dir, "bash");
        File.WriteAllText(other, "");
        foreach (var path in new[] { Path.Combine(_dir, "gone", ProgramName), Path.Combine("bin", ProgramName), other, Path.Combine(_dir, "bin") })
        {
            var status = await ReadAsync(path, Path.GetDirectoryName(found));
            Assert.Equal("not_installed", status.State);
            Assert.Null(status.Path);
        }

        Assert.Empty(_process.Commands);
    }

    [Fact]
    public async Task WithoutAPath_TheSearchUsesAbsoluteFoldersOnly_AndThenTheHomeFolder()
    {
        // A relative entry would find the program of whatever repository the backend runs in.
        var trap = Path.GetRelativePath(Environment.CurrentDirectory, Path.GetDirectoryName(CreateProgram("trap"))!);
        var pathVariable = string.Join(Path.PathSeparator, "", trap, ".", Path.Combine(_dir, "empty"));
        Assert.Equal("not_installed", (await ReadAsync(null, pathVariable)).State);
        Assert.Equal("not_installed", (await ReadAsync(null, null)).State);

        var home = CreateProgram(Path.Combine("home", ".local", "bin"));
        Assert.Equal(home, (await ReadAsync("", pathVariable)).Path);

        var first = CreateProgram("first");
        pathVariable += Path.PathSeparator + Path.GetDirectoryName(first);
        Assert.Equal(first, (await ReadAsync(null, pathVariable)).Path);

        // Looked up again every time.
        File.Delete(first);
        Assert.Equal(home, (await ReadAsync(null, pathVariable)).Path);
    }

    [Fact]
    public async Task TheSearch_NeverTakesAProgramOfAProject()
    {
        var project = Path.Combine(_dir, "project");
        var tools = CreateProgram(Path.Combine("project", "tools"));
        var packages = CreateProgram(Path.Combine("project", "node_modules", ".bin"));
        var home = CreateProgram(Path.Combine("home", ".local", "bin"));
        var pathVariable = string.Join(Path.PathSeparator, Path.GetDirectoryName(packages) + Path.DirectorySeparatorChar, Path.GetDirectoryName(tools));
        var locator = new ClaudeCodeLocator(() => pathVariable, () => Path.Combine(_dir, "home"));

        Assert.Equal(home, locator.Resolve(null, project).Path);
        // Status knows no workspace, but never takes the package folder.
        Assert.Equal(tools, locator.Resolve(null).Path);
        pathVariable = Path.GetDirectoryName(packages);
        Assert.Equal(home, (await ReadAsync(null, pathVariable)).Path);

        // The user can still choose it.
        Assert.Equal(tools, locator.Resolve(tools, project).Path);
        File.Delete(home);
        pathVariable = Path.GetDirectoryName(tools);
        Assert.Contains("only inside the folder of this chat", locator.Resolve(null, project).Problem);
    }

    [UnixFact]
    public void TheSearch_FollowsLinksIntoTheWorkspace_AndSkipsFilesThatCannotRun()
    {
        var project = Path.Combine(_dir, "project");
        CreateProgram(Path.Combine("project", "tools"));
        var link = Path.Combine(_dir, "link");
        Directory.CreateSymbolicLink(link, Path.Combine(project, "tools"));
        var plain = CreateProgram("plain");
        File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var home = CreateProgram(Path.Combine("home", ".local", "bin"));
        var pathVariable = string.Join(Path.PathSeparator, link, Path.GetDirectoryName(plain));
        var locator = new ClaudeCodeLocator(() => pathVariable, () => Path.Combine(_dir, "home"));

        Assert.Equal(home, locator.Resolve(null, project).Path);
    }

    [UnixFact]
    public async Task TheRealProcess_GetsACleanEnvironment_AndItsArgumentsUnchanged()
    {
        var program = CreateScript("printf '%s\\n' \"$@\"; env; exit 3");
        var values = new Dictionary<string, string>
        {
            ["CLAUDECODE"] = "inherited-1",
            ["CLAUDE_CODE_SESSION_ID"] = "inherited-2",
            ["ANTHROPIC_API_KEY"] = "inherited-3",
            ["ANTHROPIC_AUTH_TOKEN"] = "inherited-4",
            ["ANTHROPIC_BASE_URL"] = "inherited-5",
            ["CLAUDE_CONFIG_DIR"] = "/kept/config"
        };
        var previous = values.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var value in values)
            {
                Environment.SetEnvironmentVariable(value.Key, value.Value);
            }

            var output = await RealProcess().RunAsync(program, ["auth", "$(id) ; x"], TimeSpan.FromSeconds(20), CancellationToken.None);

            Assert.Equal(3, output.ExitCode);
            Assert.StartsWith("auth\n$(id) ; x\n", output.StandardOutput);
            Assert.DoesNotContain("inherited-", output.StandardOutput);
            Assert.Contains("CLAUDE_CONFIG_DIR=/kept/config", output.StandardOutput);
            Assert.Contains("PATH=", output.StandardOutput);
            Assert.DoesNotContain("inherited-", output.ToString());
        }
        finally
        {
            foreach (var value in previous)
            {
                Environment.SetEnvironmentVariable(value.Key, value.Value);
            }
        }
    }

    [UnixFact]
    public async Task TheRealProcess_IsStoppedAfterTheTimeout()
    {
        var program = CreateScript("exec sleep 30");
        await Assert.ThrowsAsync<TimeoutException>(() =>
            RealProcess().RunAsync(program, [], TimeSpan.FromMilliseconds(300), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task TheRealProcess_ChecksThePathAgain()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RealProcess().RunAsync("/bin/sh", ["-c", "true"], TimeSpan.FromSeconds(5), CancellationToken.None));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ClaudeCodeProcess RealProcess() => new(NullLogger<ClaudeCodeProcess>.Instance);

    private Task<Eling.Backend.Dtos.ProviderStatusView> ReadAsync(string? programPath, string? pathVariable = null) =>
        NewReader(pathVariable).ReadAsync(true, programPath, CancellationToken.None);

    private ClaudeCodeStatusReader NewReader(string? pathVariable = null) => new(
        _process,
        new ClaudeCodeLocator(() => pathVariable, () => Path.Combine(_dir, "home")),
        NullLogger<ClaudeCodeStatusReader>.Instance);

    private string CreateProgram(string folder)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, folder)).FullName, ProgramName);
        File.WriteAllText(path, "");
        MakeExecutable(path);
        return path;
    }

    private string CreateScript(string body)
    {
        var path = CreateProgram("script");
        File.WriteAllText(path, $"#!/bin/sh\n{body}\n");
        return path;
    }

    private static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
