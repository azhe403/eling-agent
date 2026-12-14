using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

[Collection(UserScopeCollection.Name)]
public sealed class DesktopSettingsStoreTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");

    public DesktopSettingsStoreTests()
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

    private static DesktopSettingsStore Store()
        => new(NullLogger<DesktopSettingsStore>.Instance);

    [Fact]
    public void BackendUrl_MissingFile_ReturnsNull()
    {
        // Act
        var actual = Store().GetBackendUrl();

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public void BackendUrl_RoundTrips()
    {
        // Act
        Store().SetBackendUrl("http://127.0.0.1:4417");
        var actual = Store().GetBackendUrl();

        // Assert
        Assert.Equal("http://127.0.0.1:4417", actual);
    }

    [Fact]
    public void WindowBounds_MissingFile_ReturnsNull()
    {
        // Act
        var actual = Store().GetWindowBounds();

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public void WindowBounds_RoundTrips_WhenValid()
    {
        // Arrange
        var bounds = new DesktopSettingsStore.WindowBounds(10, 20, 800, 600, false);

        // Act
        Store().SaveWindowBounds(bounds);
        var actual = Store().GetWindowBounds();

        // Assert
        Assert.Equal(bounds, actual);
    }

    [Theory]
    [InlineData(10, 20, 399, 600)]   // width below minimum
    [InlineData(10, 20, 800, 299)]   // height below minimum
    [InlineData(double.NaN, 20, 800, 600)]
    public void WindowBounds_Invalid_IsRejected(double x, double y, double w, double h)
    {
        // Arrange
        var bounds = new DesktopSettingsStore.WindowBounds(x, y, w, h, false);

        // Act
        Store().SaveWindowBounds(bounds);
        var actual = Store().GetWindowBounds();

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public void MemoryUiState_MissingFile_ReturnsNull()
    {
        // Act
        var actual = Store().GetMemoryUiState();

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public void MemoryUiState_RoundTrips()
    {
        // Arrange
        Store().SetMemoryUiState(new DesktopSettingsStore.MemoryUiState(
            false, ["C:\\a", "C:\\b"], "Note", "project-local", true));

        // Act
        var actual = Store().GetMemoryUiState();

        // Assert
        Assert.NotNull(actual);
        Assert.False(actual.AllSelected);
        Assert.Equal(["C:\\a", "C:\\b"], actual.SelectedRoots);
        Assert.Equal("Note", actual.SelectedType);
        Assert.Equal("project-local", actual.Tier);
        Assert.True(actual.GlobalIncluded);
    }

    [Fact]
    public void WorkspaceSort_RoundTrips()
    {
        // Arrange
        Store().SetWorkspaceSort(new DesktopSettingsStore.WorkspaceSortState(WorkspaceSortKey.Memory, true));

        // Act
        var actual = Store().GetWorkspaceSort();

        // Assert
        Assert.Equal(WorkspaceSortKey.Memory, actual.Key);
        Assert.True(actual.Flipped);
    }

    [Fact]
    public void CodebaseUiState_RoundTrips()
    {
        // Arrange
        var tabs = new[]
        {
            new DesktopSettingsStore.CodebaseTabState("t1", "alpha", "path", false, ["C:\\a"]),
            new DesktopSettingsStore.CodebaseTabState("t2", "", "content", true, [])
        };
        Store().SetCodebaseUiState(new DesktopSettingsStore.CodebaseUiState(50, "t2", "job-1", tabs));

        // Act
        var actual = Store().GetCodebaseUiState();

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(50, actual.Limit);
        Assert.Equal("t2", actual.ActiveTabId);
        Assert.Equal("job-1", actual.RebuildJobId);
        Assert.Equal(2, actual.Tabs.Length);
        Assert.Equal("alpha", actual.Tabs[0].Query);
        Assert.Equal(["C:\\a"], actual.Tabs[0].SelectedRoots);
        Assert.True(actual.Tabs[1].AllSelected);
    }

    [Fact]
    public void CloseToTray_Unchosen_ReportsNoChoice()
    {
        Assert.False(Store().HasCloseToTrayChoice());
    }

    [Fact]
    public void CloseToTray_ChosenOff_IsStillRemembered()
    {
        // Act
        Store().SetCloseToTray(false);

        // Assert
        Assert.True(Store().HasCloseToTrayChoice());
        Assert.False(Store().GetCloseToTray());
    }

    [Fact]
    public void CloseToTray_MissingFile_DefaultsToDisabled()
    {
        // Act
        var actual = Store().GetCloseToTray();

        // Assert
        Assert.False(actual);
    }

    [Fact]
    public void CloseToTray_RoundTrips()
    {
        // Act
        Store().SetCloseToTray(true);
        var actual = Store().GetCloseToTray();

        // Assert
        Assert.True(actual);
    }

    [Fact]
    public void CorruptFile_ReturnsNull_WithoutThrowing()
    {
        // Arrange — write garbage where the settings file will be
        var dir = Path.Combine(_scopeDir, "config");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "desktop-settings.json"), "{oops");

        // Act
        var url = Record.Exception(() => Store().GetBackendUrl());
        var bounds = Record.Exception(() => Store().GetWindowBounds());

        // Assert
        Assert.Null(url);
        Assert.Null(bounds);
    }
}
