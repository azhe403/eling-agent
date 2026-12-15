using System.Text.Json;
using Eling.Core.Workspaces;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

[Collection(UserScopeCollection.Name)]
public sealed class DesktopSettingsStoreTests : IDisposable
{
    private const string LegacyDocumentJson = """
        {
          "backendUrl": "http://192.168.1.10:4417",
          "memoryUi": {
            "allSelected": false,
            "selectedRoots": ["C:\\a"],
            "selectedType": "Note",
            "tier": "project-local",
            "globalIncluded": true
          }
        }
        """;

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

    /// <summary>Writes a pre-multi-instance document straight to disk, as an older build would have left it.</summary>
    private void WriteLegacyDocument(string json = LegacyDocumentJson)
    {
        var dir = Path.Combine(_scopeDir, "config");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "desktop-settings.json"), json);
    }

    private string ReadSettingsFile() =>
        File.ReadAllText(Path.Combine(_scopeDir, "config", "desktop-settings.json"));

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
    public void InstanceUiState_MissingEntry_ReturnsNull()
    {
        // Act
        var actual = Store().GetInstanceUiState("missing-instance");

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public void MemoryUiState_RoundTrips()
    {
        // Arrange
        var store = Store();
        var instanceId = store.GetActiveInstanceId();
        store.SetInstanceUiState(instanceId, new DesktopSettingsStore.InstanceUiState(
            new DesktopSettingsStore.MemoryUiState(
                false, ["C:\\a", "C:\\b"], "Note", "project-local", true),
            null, null, null));

        // Act
        var actual = Store().GetInstanceUiState(instanceId)?.MemoryUi;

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
        var store = Store();
        var instanceId = store.GetActiveInstanceId();
        store.SetInstanceUiState(instanceId, new DesktopSettingsStore.InstanceUiState(
            null,
            new DesktopSettingsStore.WorkspaceSortState(WorkspaceSortKey.Memory, true),
            null,
            null));

        // Act
        var actual = Store().GetInstanceUiState(instanceId)?.WorkspaceSort;

        // Assert
        Assert.Equal(WorkspaceSortKey.Memory, actual?.Key);
        Assert.True(actual?.Flipped);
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
        var store = Store();
        var instanceId = store.GetActiveInstanceId();
        store.SetInstanceUiState(instanceId, new DesktopSettingsStore.InstanceUiState(
            null, null, new DesktopSettingsStore.CodebaseUiState(50, "t2", "job-1", tabs), null));

        // Act
        var actual = Store().GetInstanceUiState(instanceId)?.CodebaseUi;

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
    public void Instances_MigratesLegacyBackendUrlAndUiState()
    {
        // Arrange - an older build's document: backend URL plus top-level UI state
        WriteLegacyDocument();

        // Act
        var store = Store();
        var instances = store.GetInstances();

        // Assert
        Assert.Equal(2, instances.Count);
        Assert.Equal("This PC", instances[0].Name);
        Assert.Null(instances[0].Url);
        Assert.Equal("192.168.1.10", instances[1].Name);
        Assert.Equal("http://192.168.1.10:4417", instances[1].Url);
        Assert.Equal(instances[0].Id, store.GetActiveInstanceId());
        Assert.NotNull(store.GetInstanceUiState(instances[0].Id)?.MemoryUi);
    }

    [Fact]
    public void Instances_FirstRun_HasOnlyThisPc()
    {
        // Act
        var store = Store();
        var instances = store.GetInstances();

        // Assert
        var instance = Assert.Single(instances);
        Assert.Equal("This PC", instance.Name);
        Assert.Null(instance.Url);
        Assert.True(instance.IsLocal);
        Assert.Equal(instance.Id, store.GetActiveInstanceId());
    }

    [Fact]
    public void Instances_RoundTrip_AndActiveId()
    {
        // Arrange
        var local = new ElingInstance("local-1", "This PC", null);
        var remote = new ElingInstance("remote-1", "Office", "http://192.168.1.10:4417");

        // Act
        Store().SaveInstances([local, remote], remote.Id);

        // Assert
        var store = Store();
        Assert.Equal(new[] { local, remote }, store.GetInstances());
        Assert.Equal(remote.Id, store.GetActiveInstanceId());
    }

    [Fact]
    public void ActiveInstanceId_Dangling_FallsBackToFirst()
    {
        // Arrange
        var local = new ElingInstance("local-1", "This PC", null);
        var remote = new ElingInstance("remote-1", "Office", "http://192.168.1.10:4417");
        Store().SaveInstances([local, remote], "gone");

        // Act
        var actual = Store().GetActiveInstanceId();

        // Assert
        Assert.Equal(local.Id, actual);
    }

    [Fact]
    public void Instances_UnparsableLegacyUrl_IsSkipped()
    {
        // Arrange - an older build's document with a URL that cannot be normalized
        WriteLegacyDocument("""{ "backendUrl": "not a url" }""");

        // Act
        var instances = Store().GetInstances();

        // Assert
        var instance = Assert.Single(instances);
        Assert.Equal("This PC", instance.Name);
    }

    [Fact]
    public void TwoWriters_KeepEachOthersFields()
    {
        // Arrange
        var storeA = Store();
        var storeB = Store();
        var bounds = new DesktopSettingsStore.WindowBounds(10, 20, 800, 600, false);

        // Act
        storeA.SetCloseToTray(false);
        storeB.SaveWindowBounds(bounds);

        // Assert
        var storeC = Store();
        Assert.True(storeC.HasCloseToTrayChoice());
        Assert.False(storeC.GetCloseToTray());
        Assert.Equal(bounds, storeC.GetWindowBounds());
    }

    [Fact]
    public void SetInstanceUiState_BeforeMigration_KeepsLegacyAndSavedState()
    {
        // Arrange - a legacy document: backend URL plus top-level UI state, no instances
        WriteLegacyDocument();
        var target = "instance-1";

        // Act - write per-instance state before any migrating read
        Store().SetInstanceUiState(target, new DesktopSettingsStore.InstanceUiState(
            null, null, null, WorkspaceGroupMode.Folder));

        // Assert - the migration ran before the write, so both states survive
        var store = Store();
        var instances = store.GetInstances();
        Assert.Equal(2, instances.Count);
        Assert.NotNull(store.GetInstanceUiState(instances[0].Id)?.MemoryUi);
        Assert.Equal(WorkspaceGroupMode.Folder, store.GetInstanceUiState(target)?.WorkspaceGroupMode);
    }

    [Fact]
    public void SaveInstances_BeforeMigration_KeepsLegacyUiState()
    {
        // Arrange - a legacy document: backend URL plus top-level UI state, no instances
        WriteLegacyDocument();
        var local = new ElingInstance("local-1", "This PC", null);
        var remote = new ElingInstance("remote-1", "Office", "http://192.168.1.10:4417");

        // Act - save the catalog before any migrating read
        Store().SaveInstances([local, remote], local.Id);

        // Assert - the catalog round-trips and the legacy UI state was migrated into
        // instanceUiStates instead of being left behind only in the legacy fields
        Assert.Equal(new[] { local, remote }, Store().GetInstances());

        using var document = JsonDocument.Parse(ReadSettingsFile());
        Assert.True(document.RootElement.TryGetProperty("instanceUiStates", out var states));
        var entry = Assert.Single(states.EnumerateObject());
        Assert.NotEqual(JsonValueKind.Null, entry.Value.GetProperty("memoryUi").ValueKind);
    }

    [Fact]
    public void CorruptFile_ReturnsDefaults_WithoutThrowing()
    {
        // Arrange — write garbage where the settings file will be
        var dir = Path.Combine(_scopeDir, "config");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "desktop-settings.json"), "{oops");

        // Act
        var bounds = Record.Exception(() => Store().GetWindowBounds());
        var closeToTray = Record.Exception(() => Store().GetCloseToTray());

        // Assert
        Assert.Null(bounds);
        Assert.Null(closeToTray);
    }

    [Fact]
    public void CorruptFile_IsNotOverwrittenByMigration()
    {
        // Arrange
        var dir = Path.Combine(_scopeDir, "config");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "desktop-settings.json");
        File.WriteAllText(path, "{oops");

        // Act - a migrating read must not rewrite a file it could not parse
        Store().GetInstances();

        // Assert - the corrupt content survives for manual recovery
        Assert.Equal("{oops", File.ReadAllText(path));
    }

    [Fact]
    public void RemoveInstanceUiState_DropsOnlyThatEntry()
    {
        // Arrange
        var store = Store();
        store.SetInstanceUiState("instance-1", new DesktopSettingsStore.InstanceUiState(
            null, null, null, WorkspaceGroupMode.Folder));
        store.SetInstanceUiState("instance-2", new DesktopSettingsStore.InstanceUiState(
            null, null, null, WorkspaceGroupMode.Repo));

        // Act
        store.RemoveInstanceUiState("instance-1");

        // Assert
        Assert.Null(Store().GetInstanceUiState("instance-1"));
        Assert.NotNull(Store().GetInstanceUiState("instance-2"));
    }

    [Fact]
    public void SetInstanceUiState_MergesFieldsInsteadOfReplacing()
    {
        // Arrange
        const string id = "instance-1";
        var store = Store();
        store.SetInstanceUiState(id, new DesktopSettingsStore.InstanceUiState(
            new DesktopSettingsStore.MemoryUiState(true, [], "All", "all", false), null, null, null));

        // Act - a different page saves its own field
        store.SetInstanceUiState(id, new DesktopSettingsStore.InstanceUiState(
            null, new DesktopSettingsStore.WorkspaceSortState(WorkspaceSortKey.Name, true), null, null));

        // Assert - the earlier field survives
        var state = Store().GetInstanceUiState(id);
        Assert.NotNull(state?.MemoryUi);
        Assert.NotNull(state?.WorkspaceSort);
    }
}
