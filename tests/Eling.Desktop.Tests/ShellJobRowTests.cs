using Eling.Desktop.Models;

namespace Eling.Desktop.Tests;

/// <summary>
/// The list row's display facts: the command stays whole, and the second line
/// carries the workspace, status, pid and start time.
/// </summary>
public class ShellJobRowTests
{
    [Fact]
    public void KeepsTheWholeCommand_AndSplitsTheFactsOntoTheirOwnLine()
    {
        var row = new ShellJobRow(new ShellJobRecordDto
        {
            Id = "j1",
            Command = "mise exec -- dotnet watch --non-interactive --no-restore",
            WorkingDirectory = "C:\\work\\eling-agent",
            Pid = 4242,
            Status = "Running",
            StartedAt = new DateTimeOffset(2026, 12, 16, 5, 0, 0, TimeSpan.Zero),
            RestartPolicy = "Always"
        });

        Assert.Equal("mise exec -- dotnet watch --non-interactive --no-restore", row.Command);
        Assert.Equal("eling-agent", row.Workspace);
        Assert.Equal("4242", row.PidText);
        Assert.Matches(@"^\d{2}-\d{2} \d{2}:\d{2}$", row.StartedText);
        Assert.True(row.HasPolicyBadge);
    }

    [Fact]
    public void RelativeDirectoryHasNoWorkspaceName()
    {
        var row = new ShellJobRow(new ShellJobRecordDto { WorkingDirectory = "." });

        Assert.Equal("", row.Workspace);
        Assert.Equal("—", row.PidText);
    }

    [Fact]
    public void PolicyBadgeCarriesTheShortLabel()
    {
        var row = new ShellJobRow(new ShellJobRecordDto
        {
            RestartPolicy = "UnlessStopped",
            Tag = "references-local"
        });

        Assert.True(row.HasPolicyBadge);
        Assert.Equal("↻ Unless stopped", row.PolicyBadge);
        Assert.Equal("Auto start: Unless stopped", row.PolicyTooltip);
        Assert.True(row.HasTag);
    }

    [Fact]
    public void ApplyRepaintsTheFacts()
    {
        var row = new ShellJobRow(new ShellJobRecordDto
        {
            Id = "j1",
            Command = "a",
            WorkingDirectory = "/w/one",
            Pid = 1
        });

        row.Apply(new ShellJobRecordDto
        {
            Id = "j1",
            Command = "b",
            WorkingDirectory = "/w/two",
            Pid = 2
        });

        Assert.Equal("b", row.Command);
        Assert.Equal("two", row.Workspace);
        Assert.Equal("2", row.PidText);
    }
}
