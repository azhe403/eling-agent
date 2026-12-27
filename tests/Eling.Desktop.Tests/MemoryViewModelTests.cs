using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The memory page's per-instance UI state: a filter set by one instance is
/// restored by the next view model of the same instance and never leaks into
/// another instance.
/// </summary>
[Collection(UserScopeCollection.Name)]
public sealed class MemoryViewModelTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"memory-vm-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");

    public MemoryViewModelTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        if (Directory.Exists(_scopeDir))
            Directory.Delete(_scopeDir, recursive: true);
    }

    private static MemoryViewModel Create(string instanceId)
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance);
        return new MemoryViewModel(
            api,
            new ElingInstance(instanceId, "This PC", null),
            new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance),
            NullLogger<MemoryViewModel>.Instance,
            NullLoggerFactory.Instance);
    }

    [Fact]
    public void MemoryUiState_PersistsAndRestores()
    {
        // Arrange - one instance changes its filters
        var first = Create("instance-1");
        first.SelectedType = "Note";
        first.GlobalIncluded = true;

        // Act - a fresh view model for the same instance restores them
        var second = Create("instance-1");

        // Assert
        Assert.Equal("Note", second.SelectedType);
        Assert.True(second.GlobalIncluded);
    }

    [Fact]
    public void MemoryUiState_IsScopedPerInstance()
    {
        // Arrange
        var first = Create("instance-1");
        first.SelectedType = "Note";

        // Act - another instance starts from the defaults
        var other = Create("instance-2");

        // Assert
        Assert.Equal("All", other.SelectedType);
    }

    [Fact]
    public void WorkspaceGrouping_IsRemembered()
    {
        var first = Create("instance-1");
        Assert.Equal("Repo", first.Scope.Grouping.Selected.Text);

        first.Scope.Grouping.Choices[2].Choose();

        Assert.Equal("Folder", Create("instance-1").Scope.Grouping.Selected.Text);
    }
}
