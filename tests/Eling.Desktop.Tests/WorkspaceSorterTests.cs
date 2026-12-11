using System;
using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

public sealed class WorkspaceSorterTests
{
    private static WorkspaceItemDto Workspace(
        string name,
        bool running = false,
        DateTimeOffset? heartbeat = null,
        long? memory = null,
        double? cpu = null,
        string? indexed = null) =>
        new(
            root: name,
            repositoryRoot: null,
            name: name,
            isRunning: running,
            processCount: running ? 1 : 0,
            singlePid: null,
            transport: null,
            ownerPort: null,
            lastHeartbeat: heartbeat ?? default,
            totalMemoryBytes: memory,
            totalCpuPercent: cpu,
            files: 0,
            chunks: 0,
            lastIndexedAt: indexed,
            dbFileName: null,
            dbPath: null,
            dbSizeBytes: 0,
            processes: []);

    private static string[] Names(WorkspaceSortKey key, bool flipped, params WorkspaceItemDto[] rows) =>
        WorkspaceSorter.Sort(rows, key, flipped).Select(workspace => workspace.Name).ToArray();

    [Fact]
    public void Name_Natural_SortsAlphabetically()
    {
        // Act
        var actual = Names(WorkspaceSortKey.Name, false,
            Workspace("charlie"), Workspace("alpha"), Workspace("bravo"));

        // Assert
        Assert.Equal(["alpha", "bravo", "charlie"], actual);
    }

    [Fact]
    public void Name_Flipped_MirrorsTheWholeReading()
    {
        // Act
        var actual = Names(WorkspaceSortKey.Name, true,
            Workspace("charlie"), Workspace("alpha"), Workspace("bravo"));

        // Assert
        Assert.Equal(["charlie", "bravo", "alpha"], actual);
    }

    [Fact]
    public void Status_Natural_PutsRunningFirst()
    {
        // Act
        var actual = Names(WorkspaceSortKey.Status, false,
            Workspace("offline-a"), Workspace("running", running: true), Workspace("offline-b"));

        // Assert
        Assert.Equal("running", actual[0]);
    }

    [Fact]
    public void Memory_MissingReadingsStayLast_InBothDirections()
    {
        // Arrange
        var rows = new[]
        {
            Workspace("none"),
            Workspace("small", memory: 100),
            Workspace("big", memory: 900),
        };

        // Act
        var natural = Names(WorkspaceSortKey.Memory, false, rows);
        var flipped = Names(WorkspaceSortKey.Memory, true, rows);

        // Assert
        Assert.Equal(["big", "small", "none"], natural);
        Assert.Equal(["small", "big", "none"], flipped);
    }

    [Fact]
    public void Tie_BreaksByNameAscending_EvenWhenFlipped()
    {
        // Arrange - equal heartbeat, different names
        var rows = new[]
        {
            Workspace("zeta", heartbeat: DateTimeOffset.UnixEpoch),
            Workspace("alpha", heartbeat: DateTimeOffset.UnixEpoch),
        };

        // Act
        var actual = Names(WorkspaceSortKey.Active, true, rows);

        // Assert
        Assert.Equal(["alpha", "zeta"], actual);
    }

    [Fact]
    public void Indexed_NeverIndexedStaysLast()
    {
        // Act
        var actual = Names(WorkspaceSortKey.Indexed, false,
            Workspace("never"),
            Workspace("old", indexed: "2026-01-01T00:00:00Z"),
            Workspace("new", indexed: "2026-12-01T00:00:00Z"));

        // Assert
        Assert.Equal(["new", "old", "never"], actual);
    }
}
