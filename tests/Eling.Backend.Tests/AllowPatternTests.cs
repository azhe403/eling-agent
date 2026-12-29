using Eling.Backend.Agent.Services;

namespace Eling.Backend.Tests;

public sealed class AllowPatternTests
{
    private static string[] Words(string line) => [.. ShellCommandReader.Read(line, ShellDialect.Posix)![0]];

    [Theory]
    [InlineData("git status *", "git status", true)]
    [InlineData("git status *", "git status --short", true)]
    [InlineData("git status *", "git stash", false)]
    [InlineData("git status *", "git", false)]
    [InlineData("git status", "git status", true)]
    [InlineData("git status", "git status --short", false)]
    public void Matches_ComparesWholeWords(string pattern, string command, bool expected) =>
        Assert.Equal(expected, AllowPattern.Parse(pattern)!.Matches(Words(command)));

    [Theory]
    [InlineData("*")]
    [InlineData(" * ")]
    [InlineData("* status")]
    [InlineData("git status; rm x")]
    [InlineData("echo $HOME")]
    [InlineData("")]
    public void Parse_RefusesPatternsThatAreNotOnePlainCommand(string pattern) => Assert.Null(AllowPattern.Parse(pattern));

    [Theory]
    [InlineData("git status --short", "git status *")]
    [InlineData("ls -la query", "ls *")]
    [InlineData("gh pr view 3", "gh pr view *")]
    [InlineData("git log --grep='a b'", "git log *")]
    [InlineData("git branch -D main", "git branch -D main")]
    [InlineData("gh pr merge 3", "gh pr merge 3")]
    [InlineData("git stash drop", "git stash drop")]
    [InlineData("pnpm run test", "pnpm run test")]
    [InlineData("rg --pre sh x", "rg --pre sh x")]
    [InlineData("cd docs", "cd docs")]
    [InlineData("find . -name '*'", "find . -name '*'")]
    [InlineData("./build.sh", "./build.sh")]
    public void Suggest_WidensOnlyProgramsThatRead(string command, string expected)
    {
        var suggestion = AllowPatternSuggester.Suggest(Words(command));

        Assert.Equal(expected, suggestion);
        Assert.True(AllowPattern.Parse(suggestion)!.Matches(Words(command)));
    }
}
