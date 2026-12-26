using System.Text;
using CliWrap;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>Runs the script with bash and a stub for claude, in a home of its own.</summary>
public sealed class ClaudeSignInScriptTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("claude-script-").FullName;
    private readonly string _home;
    private readonly string _log;

    public ClaudeSignInScriptTests()
    {
        _home = Path.Combine(_root, "home");
        _log = Path.Combine(_root, "log");
        Directory.CreateDirectory(_home);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Writes down its arguments and every variable that should be gone.</summary>
    private string Claude(int exitCode = 0) => $"""
        #!/bin/bash
        printf 'claude[%s]' "$@" >> '{_log}'
        env | grep -E '^(CLAUDE|ANTHROPIC)' >> '{_log}'
        exit {exitCode}

        """;

    private static void WriteProgram(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.Replace("\r\n", "\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<string> RunAsync(string script)
    {
        var file = Path.Combine(_root, "script", "claude-sign-in.command");
        WriteProgram(file, script);
        var output = new StringBuilder();
        var command = Cli.Wrap("/bin/bash")
            .WithArguments([file])
            .WithEnvironmentVariables(new Dictionary<string, string?>
            {
                ["HOME"] = _home,
                ["PATH"] = "/usr/bin:/bin",
                ["CLAUDE_CONFIG_DIR"] = "/leak",
                ["CLAUDECODE"] = "1",
                ["ANTHROPIC_API_KEY"] = "leak",
                ["ANTHROPIC_AUTH_TOKEN"] = "leak",
                ["ANTHROPIC_BASE_URL"] = "leak"
            })
            .WithStandardInputPipe(PipeSource.Create(async (input, ct) =>
            {
                // It waits for Enter, which the run time below shows.
                await Task.Delay(300, ct);
                await input.WriteAsync("\n"u8.ToArray(), ct);
            }))
            .WithStandardOutputPipe(PipeTarget.ToStringBuilder(output))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(output))
            .WithValidation(CommandResultValidation.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var result = await command.ExecuteAsync(timeout.Token);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.RunTime >= TimeSpan.FromMilliseconds(250));
        Assert.False(Directory.Exists(Path.GetDirectoryName(file)));
        Assert.Contains("Press Enter to close this window.", output.ToString());
        return output.ToString();
    }

    private string Log => File.Exists(_log) ? File.ReadAllText(_log) : "";

    [Theory]
    [InlineData("with space")]
    [InlineData("it's \"quoted\"")]
    [InlineData("$HOME $(touch pwned) `touch pwned`")]
    [InlineData("; touch pwned; #\\")]
    [InlineData("-n\nnew line")]
    public async Task SignIn_TakesThePathAsData(string folder)
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Path.Combine(_root, folder, "claude");
        WriteProgram(program, Claude());

        var output = await RunAsync(ClaudeSignInScript.Create(program, isWindows: false));

        Assert.Equal("claude[auth]claude[login]", Log);
        Assert.Contains("Signed in. You can go back to Eling.", output);
        Assert.Contains("The browser page says \"Claude Code\", not \"Eling\".", output);
        Assert.Empty(Directory.GetFiles(_root, "pwned", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task SignIn_ThatFails_SaysSo()
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Path.Combine(_root, "claude");
        WriteProgram(program, Claude(exitCode: 1));

        var output = await RunAsync(ClaudeSignInScript.Create(program, isWindows: false));

        Assert.Contains("The sign-in did not work.", output);
        Assert.DoesNotContain("Signed in.", output);
    }

    [Fact]
    public void WindowsScripts_QuoteThePath_AndUnsetTheVariables()
    {
        var script = ClaudeSignInScript.Create("C:\\It's $env:X \u2019; calc\\claude.exe", isWindows: true);

        Assert.EndsWith("SignIn 'C:\\It''s $env:X \u2019\u2019; calc\\claude.exe'\n", script);
        Assert.Contains("-like 'CLAUDE*'", script);
        Assert.Contains("The browser page says \"Claude Code\", not \"Eling\".", script);
        Assert.Contains("'ANTHROPIC_API_KEY', 'ANTHROPIC_AUTH_TOKEN', 'ANTHROPIC_BASE_URL'", script);
    }

    [Theory]
    [InlineData("/usr/bin/claude", true)]
    [InlineData("/a b/claude", true)]
    [InlineData(@"C:\x\claude.exe", true)]
    [InlineData(@"C:\x\claude.cmd", true)]
    [InlineData("claude", false)]
    [InlineData("./claude", false)]
    [InlineData("/bin/sh", false)]
    [InlineData(@"/tmp/x\claude", false)]
    [InlineData("", false)]
    public void ProgramPath_IsAFullPathToClaude(string path, bool expected) =>
        Assert.Equal(expected, ClaudeSignInScript.IsProgramPath(path));
}
