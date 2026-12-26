using System.ComponentModel;
using CliWrap;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>Which terminal is started and how. No test starts one.</summary>
public sealed class TerminalLauncherTests : IDisposable
{
    private readonly List<Command> _starts = [];
    private readonly Dictionary<string, string?> _previous = [];

    public void Dispose()
    {
        foreach (var variable in _previous)
        {
            Environment.SetEnvironmentVariable(variable.Key, variable.Value);
        }

        foreach (var file in _starts.Select(FileOf).Distinct())
        {
            if (Path.GetDirectoryName(file) is { } folder && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The script is the last argument, and its path needs no quotes.</summary>
    private static string FileOf(Command start) => OperatingSystem.IsWindows()
        ? start.EnvironmentVariables["ELING_TERMINAL_FILE"]!
        : start.Arguments.Split(' ')[^1];

    private static string TerminalOf(Command start) => Path.GetFileName(start.Arguments.Split(" sh ")[1].Split(' ')[0]);

    private void SetVariable(string name)
    {
        _previous[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "leak");
    }

    private TerminalLauncher Create(Func<string, bool> isInstalled, Func<Command, int?> run) => new(
        NullLogger<TerminalLauncher>.Instance,
        name => isInstalled(name) ? $"/usr/bin/{name}" : null,
        start =>
        {
            _starts.Add(start);
            return Task.FromResult(run(start));
        });

    [Theory]
    [InlineData("xdg-terminal-exec", "bash FILE")]
    [InlineData("x-terminal-emulator", "-e bash FILE")]
    [InlineData("ptyxis", "-- bash FILE")]
    [InlineData("gnome-terminal", "-- bash FILE")]
    [InlineData("konsole", "-e bash FILE")]
    [InlineData("xfce4-terminal", "-x bash FILE")]
    [InlineData("kitty", "bash FILE")]
    [InlineData("alacritty", "-e bash FILE")]
    [InlineData("foot", "bash FILE")]
    [InlineData("xterm", "-e bash FILE")]
    public async Task EachLinuxTerminal_GetsItsOwnArguments(string terminal, string arguments)
    {
        if (!OperatingSystem.IsLinux()) return;

        Assert.Null(await Create(name => name == terminal, _ => null).StartAsync("echo $HOME"));

        var start = Assert.Single(_starts);
        var file = FileOf(start);
        Assert.Equal("/bin/sh", start.TargetFilePath);
        // Cut off from Eling, so the window stays when Eling closes.
        Assert.Equal(
            $"-c \"exec \\\"$@\\\" </dev/null >/dev/null 2>&1\" sh /usr/bin/{terminal} {arguments}",
            start.Arguments.Replace(file, "FILE"));
        Assert.Equal("echo $HOME", File.ReadAllText(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(file)!));
    }

    [Fact]
    public async Task Terminals_AreTriedInOrder_UntilOneOpens()
    {
        if (!OperatingSystem.IsLinux()) return;
        var launcher = Create(_ => true, start => TerminalOf(start) switch
        {
            "xdg-terminal-exec" => throw new Win32Exception(2),
            "konsole" => 0,
            _ => 1
        });

        Assert.Null(await launcher.StartAsync("x"));

        Assert.Equal(
            ["xdg-terminal-exec", "x-terminal-emulator", "ptyxis", "gnome-terminal", "konsole"],
            _starts.Select(TerminalOf));
    }

    [Fact]
    public async Task ATerminalThatRanTheScript_IsNotFollowedByAnother()
    {
        if (!OperatingSystem.IsLinux()) return;
        var launcher = Create(_ => true, start =>
        {
            File.Delete(FileOf(start));
            return 1;
        });

        Assert.Null(await launcher.StartAsync("x"));
        Assert.Single(_starts);
    }

    [Fact]
    public async Task WhenNothingOpens_TheReasonIsReturned_AndTheFileIsRemoved()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.Equal("No terminal program was found on this computer.", await Create(_ => false, _ => null).StartAsync("x"));

        Assert.Equal("xterm could not open a window (exit code 7).", await Create(name => name == "xterm", _ => 7).StartAsync("x"));

        Assert.False(Directory.Exists(Path.GetDirectoryName(FileOf(_starts[0]))));
    }

    [Fact]
    public async Task TheTerminal_DoesNotInheritClaudeOrAnthropicVariables()
    {
        string[] names = ["CLAUDE_CONFIG_DIR", "CLAUDECODE", "CLAUDE_TEST_ONLY", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"];
        foreach (var name in names) SetVariable(name);
        SetVariable("ELING_TERMINAL_TEST");

        await Create(_ => true, _ => null).StartAsync("x");

        // Null removes an inherited variable.
        Assert.All(names, name => Assert.True(_starts[0].EnvironmentVariables.TryGetValue(name, out var value) && value is null));
        Assert.DoesNotContain("ELING_TERMINAL_TEST", _starts[0].EnvironmentVariables.Keys);
    }
}
