using Eling.Backend.Shell;
using Eling.Core.Database;
using Eling.Core.Shell;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>The job list follows docs/sorting-standard.md: the server orders it.</summary>
public sealed class ShellJobSortTests
{
    private static readonly DateTimeOffset Base = DateTimeOffset.Parse("2026-12-01T00:00:00Z");

    private static ShellJobRecord Job(
        string id,
        string command = "cmd",
        string directory = ".",
        ShellJobStatus status = ShellJobStatus.Exited,
        int hours = 0)
        => new()
        {
            Id = id,
            Command = command,
            WorkingDirectory = directory,
            Status = status,
            StartedAt = Base.AddHours(hours)
        };

    private static string[] Ids(IEnumerable<ShellJobRecord> jobs) => [.. jobs.Select(job => job.Id)];

    private static string[] Apply(ShellJobRecord[] jobs, string? sort, string? order)
    {
        ShellJobSort.TryParseKey(sort, out var key);
        DatabaseConnectionSort.TryParseOrder(order, out var direction);
        return Ids(ShellJobSort.Apply(jobs, key, direction));
    }

    [Fact]
    public void Default_IsNameAscending_AndReadsNumbersAsNumbers()
    {
        var jobs = new[] { Job("a", "run10"), Job("b", "Run2"), Job("c", "alpha") };

        Assert.Equal(["c", "b", "a"], Apply(jobs, null, null));
        Assert.Equal(["a", "b", "c"], Apply(jobs, "name", "desc"));
    }

    [Fact]
    public void Started_AscendingIsNewestFirst_DescendingIsTheMirror()
    {
        var jobs = new[] { Job("old", hours: 1), Job("new", hours: 3), Job("mid", hours: 2) };

        Assert.Equal(["new", "mid", "old"], Apply(jobs, "started", "asc"));
        Assert.Equal(["old", "mid", "new"], Apply(jobs, "started", "desc"));
    }

    [Fact]
    public void Status_RanksRunningExitedStoppedLost()
    {
        var jobs = new[]
        {
            Job("lost", status: ShellJobStatus.Lost),
            Job("stopped", status: ShellJobStatus.Stopped),
            Job("running", status: ShellJobStatus.Running),
            Job("exited", status: ShellJobStatus.Exited)
        };

        Assert.Equal(["running", "exited", "stopped", "lost"], Apply(jobs, "status", "asc"));
        Assert.Equal(["lost", "stopped", "exited", "running"], Apply(jobs, "status", "desc"));
    }

    [Fact]
    public void Workspace_SortsByLastFolder_AndAJobWithoutOneIsLastInBothDirections()
    {
        var jobs = new[]
        {
            Job("none", directory: "."),
            Job("zeta", directory: "/srv/zeta"),
            Job("alpha", directory: "C:\\code\\Alpha\\")
        };

        Assert.Equal(["alpha", "zeta", "none"], Apply(jobs, "workspace", "asc"));
        Assert.Equal(["zeta", "alpha", "none"], Apply(jobs, "workspace", "desc"));
    }

    [Fact]
    public void EqualReadings_FallBackToNameAToZ_WhicheverWayTheColumnRuns()
    {
        var jobs = new[]
        {
            Job("b", "bravo", status: ShellJobStatus.Running),
            Job("a", "alpha", status: ShellJobStatus.Running)
        };

        Assert.Equal(["a", "b"], Apply(jobs, "status", "asc"));
        Assert.Equal(["a", "b"], Apply(jobs, "status", "desc"));
    }

    [Fact]
    public void UnknownKeyOrOrder_FallsBackToTheDefaultInsteadOfFailing()
    {
        var jobs = new[] { Job("b", "bravo"), Job("a", "alpha") };

        Assert.Equal(["a", "b"], Apply(jobs, "pid", "sideways"));
    }

    [Fact]
    public void Apply_DoesNotReorderItsInput()
    {
        var jobs = new[] { Job("b", "bravo"), Job("a", "alpha") };

        Apply(jobs, "name", "asc");

        Assert.Equal(["b", "a"], Ids(jobs));
    }

    [Theory]
    [InlineData("C:\\code\\alpha-app\\", "alpha-app")]
    [InlineData("/srv/beta-api", "beta-api")]
    [InlineData(".", "")]
    [InlineData("", "")]
    public void WorkspaceName_IsTheLastFolder(string directory, string expected)
        => Assert.Equal(expected, ShellJobSort.WorkspaceName(directory));
}
