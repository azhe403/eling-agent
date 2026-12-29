using Eling.Backend.Agent.Services;

namespace Eling.Backend.Tests;

public sealed class ShellCommandReaderTests
{
    private static string Read(string line, ShellDialect dialect = ShellDialect.Posix) =>
        ShellCommandReader.Read(line, dialect) is { } commands
            ? string.Join(" / ", commands.Select(words => string.Join('|', words)))
            : "asked";

    [Theory]
    [InlineData("git status --short -uall", "git|status|--short|-uall")]
    [InlineData("git status; git diff", "git|status / git|diff")]
    [InlineData("a && b || c | d\ne", "a / b / c / d / e")]
    [InlineData("git log --grep='a; rm -rf x'", "git|log|--grep=a; rm -rf x")]
    [InlineData("grep \"a|b\" file", "grep|a|b|file")]
    [InlineData("ls missing 2>/dev/null; git log 2>&1 | head -n 5", "ls|missing / git|log / head|-n|5")]
    [InlineData("ls &>/dev/null", "ls")]
    [InlineData("ls # list; rm x", "ls")]
    public void Read_SplitsPlainLinesIntoCommands(string line, string expected) => Assert.Equal(expected, Read(line));

    [Theory]
    [InlineData("echo $(rm -rf x)")]
    [InlineData("echo `rm -rf x`")]
    [InlineData("echo \"$(rm -rf x)\"")]
    [InlineData("find . $FLAGS")]
    [InlineData("git log > out.txt")]
    [InlineData("git log >> out.txt")]
    [InlineData("git log 2>/dev/nullx")]
    [InlineData("wc -l < file")]
    [InlineData("(cd x; ls)")]
    [InlineData("for f in a b; do cat x; done")]
    [InlineData("GIT_EXTERNAL_DIFF=evil git diff")]
    [InlineData("sleep 5 & rm x")]
    [InlineData("git status \\\n; rm x")]
    [InlineData("echo 'unterminated")]
    [InlineData("git status\r\nrm x")]
    [InlineData("")]
    public void Read_GivesUpOnAnythingThatCouldRunSomethingElse(string line) => Assert.Equal("asked", Read(line));

    [Theory]
    [InlineData("echo 'a & del x'")]
    [InlineData("echo %PATH%")]
    [InlineData("echo a ^& del x")]
    public void Read_DoesNotTrustPosixQuotingOnCmd(string line) => Assert.Equal("asked", Read(line, ShellDialect.Cmd));
}
