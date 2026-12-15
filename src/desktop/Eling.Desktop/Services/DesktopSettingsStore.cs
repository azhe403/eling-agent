using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Eling.Core.Scope;
using Eling.Core.Serialization;
using Eling.Core.Workspaces;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

public sealed class DesktopSettingsStore(ILogger<DesktopSettingsStore> logger)
{
    private const string FileName = "desktop-settings.json";
    private const string LocalInstanceName = "This PC";

    private static JsonSerializerOptions JsonOptions => JsonDefaults.Shared;

    public const double MinWindowWidth = 400;
    public const double MinWindowHeight = 300;

    public string? GetBackendUrl()
    {
        return ReadDocument()?.BackendUrl is { } backendUrl &&
            !string.IsNullOrWhiteSpace(backendUrl)
            ? backendUrl
            : null;
    }

    public void SetBackendUrl(string? backendUrl)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { BackendUrl = backendUrl });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save desktop settings");
        }
    }

    /// <summary>
    /// The registered instances. A legacy single-backend document is migrated
    /// on first read and persisted once; later reads return the stored list.
    /// </summary>
    public IReadOnlyList<ElingInstance> GetInstances()
    {
        try
        {
            return ReadMigratedDocument().Instances ?? new List<ElingInstance>();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read instances");
            return Array.Empty<ElingInstance>();
        }
    }

    /// <summary>The active instance id, falling back to the first instance when the stored id is dangling.</summary>
    public string GetActiveInstanceId()
    {
        try
        {
            return ResolveActiveInstanceId(ReadMigratedDocument());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read active instance");
            return string.Empty;
        }
    }

    public void SaveInstances(IReadOnlyList<ElingInstance> instances, string activeInstanceId)
    {
        try
        {
            var current = ReadMigratedDocument();
            WriteDocument(current with
            {
                Instances = instances.ToList(),
                ActiveInstanceId = activeInstanceId,
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save instances");
        }
    }

    /// <summary>One instance's UI state, or null until that instance has saved something.</summary>
    public InstanceUiState? GetInstanceUiState(string instanceId)
    {
        try
        {
            return ReadMigratedDocument().InstanceUiStates?.GetValueOrDefault(instanceId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read instance UI state");
            return null;
        }
    }

    public void SetInstanceUiState(string instanceId, InstanceUiState state)
    {
        try
        {
            var current = ReadMigratedDocument();
            WriteDocument(current with
            {
                InstanceUiStates = WithInstanceState(current.InstanceUiStates, instanceId, state),
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save instance UI state");
        }
    }

    public WorkspaceGroupMode GetWorkspaceGroupMode(string? instanceId = null)
    {
        try
        {
            return GetUiState(ReadMigratedDocument(), instanceId)?.WorkspaceGroupMode is { } mode &&
                Enum.IsDefined(mode)
                ? mode
                : WorkspaceGroupMode.Repo;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read workspace group mode");
            return WorkspaceGroupMode.Repo;
        }
    }

    public void SetWorkspaceGroupMode(WorkspaceGroupMode mode, string? instanceId = null)
    {
        try
        {
            UpdateUiState(instanceId, state => state with { WorkspaceGroupMode = mode });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save workspace group mode");
        }
    }

    public bool GetSidebarCollapsed()
    {
        try
        {
            return ReadDocument()?.SidebarCollapsed ?? false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read sidebar state");
            return false;
        }
    }

    public void SetSidebarCollapsed(bool collapsed)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { SidebarCollapsed = collapsed });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save sidebar state");
        }
    }

    public MemoryUiState? GetMemoryUiState(string? instanceId = null)
    {
        try
        {
            return GetUiState(ReadMigratedDocument(), instanceId)?.MemoryUi;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read memory UI state");
            return null;
        }
    }

    public void SetMemoryUiState(MemoryUiState state, string? instanceId = null)
    {
        try
        {
            UpdateUiState(instanceId, current => current with { MemoryUi = state });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save memory UI state");
        }
    }

    public WorkspaceSortState GetWorkspaceSort(string? instanceId = null)
    {
        try
        {
            return GetUiState(ReadMigratedDocument(), instanceId)?.WorkspaceSort ??
                new WorkspaceSortState(WorkspaceSortKey.Name, false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read workspace sort");
            return new WorkspaceSortState(WorkspaceSortKey.Name, false);
        }
    }

    public void SetWorkspaceSort(WorkspaceSortState state, string? instanceId = null)
    {
        try
        {
            UpdateUiState(instanceId, current => current with { WorkspaceSort = state });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save workspace sort");
        }
    }

    /// <summary>
    /// The codebase page's UI state: search tabs, the active tab, the result
    /// limit and the running rebuild job. Null until the page has saved once.
    /// </summary>
    public CodebaseUiState? GetCodebaseUiState(string? instanceId = null)
    {
        try
        {
            return GetUiState(ReadMigratedDocument(), instanceId)?.CodebaseUi;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read codebase UI state");
            return null;
        }
    }

    public void SetCodebaseUiState(CodebaseUiState state, string? instanceId = null)
    {
        try
        {
            UpdateUiState(instanceId, current => current with { CodebaseUi = state });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save codebase UI state");
        }
    }

    /// <summary>True once the user has answered the close-to-tray prompt (either way); a missing field means never asked.</summary>
    public bool HasCloseToTrayChoice()
    {
        try
        {
            return ReadDocument()?.CloseToTray is not null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read close-to-tray setting");
            return false;
        }
    }

    public bool GetCloseToTray()
    {
        try
        {
            return ReadDocument()?.CloseToTray ?? false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read close-to-tray setting");
            return false;
        }
    }

    /// <summary>Raised after the close-to-tray choice is written, so the live tray icon can follow it.</summary>
    public event Action<bool>? CloseToTrayChanged;

    public void SetCloseToTray(bool enabled)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { CloseToTray = enabled });
            logger.LogInformation("Close-to-tray set to {Enabled}", enabled);
            CloseToTrayChanged?.Invoke(enabled);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save close-to-tray setting");
        }
    }

    public WindowBounds? GetWindowBounds()
    {
        try
        {
            var window = ReadDocument()?.Window;
            return window is not null && IsValid(window) ? window : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read window bounds");
            return null;
        }
    }

    public void SaveWindowBounds(WindowBounds bounds)
    {
        try
        {
            if (!IsValid(bounds))
            {
                return;
            }

            var current = ReadDocument();
            WriteDocument(current with { Window = bounds });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save window bounds");
        }
    }

    private static bool IsValid(WindowBounds bounds) =>
        double.IsFinite(bounds.X) &&
        double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) &&
        double.IsFinite(bounds.Height) &&
        bounds.Width >= MinWindowWidth &&
        bounds.Height >= MinWindowHeight;

    /// <summary>
    /// Reads the document, migrating the legacy single-backend shape first when
    /// no instance list is stored yet.
    /// </summary>
    private SettingsDocument ReadMigratedDocument()
    {
        var document = ReadDocument();
        return document.Instances is { Count: > 0 } ? document : Migrate(document);
    }

    /// <summary>
    /// One-time migration of the legacy single-backend document: seeds the local
    /// instance, keeps the old backend URL as a named remote entry, and moves the
    /// legacy top-level UI state onto the local instance. The legacy fields stay
    /// in the file for rollback safety but are no longer read afterwards.
    /// </summary>
    private SettingsDocument Migrate(SettingsDocument document)
    {
        var local = new ElingInstance(NewInstanceId(), LocalInstanceName, null);
        var instances = new List<ElingInstance> { local };

        if (!string.IsNullOrWhiteSpace(document.BackendUrl) &&
            InstanceUrl.TryNormalize(document.BackendUrl, out var url, out _))
        {
            instances.Add(new ElingInstance(NewInstanceId(), InstanceUrl.SuggestName(url), url));
        }

        var migrated = document with
        {
            Instances = instances,
            ActiveInstanceId = local.Id,
            InstanceUiStates = new Dictionary<string, InstanceUiState>
            {
                [local.Id] = new InstanceUiState(
                    document.MemoryUi,
                    document.WorkspaceSort,
                    document.CodebaseUi,
                    document.WorkspaceGroupMode),
            },
        };

        WriteDocument(migrated);
        logger.LogInformation("Migrated desktop settings to {Count} instance(s)", instances.Count);
        return migrated;
    }

    private static string ResolveActiveInstanceId(SettingsDocument document)
    {
        var instances = document.Instances ?? new List<ElingInstance>();
        var active = document.ActiveInstanceId;
        return active is not null && instances.Any(instance => instance.Id == active)
            ? active
            : instances.FirstOrDefault()?.Id ?? string.Empty;
    }

    private static InstanceUiState? GetUiState(SettingsDocument document, string? instanceId) =>
        document.InstanceUiStates?.GetValueOrDefault(instanceId ?? ResolveActiveInstanceId(document));

    /// <summary>
    /// Applies one UI-state change to one instance (the active one when no id is
    /// given). Re-reads the document first so a concurrent writer's fields are
    /// never dropped.
    /// </summary>
    private void UpdateUiState(string? instanceId, Func<InstanceUiState, InstanceUiState> update)
    {
        var document = ReadMigratedDocument();
        var target = instanceId ?? ResolveActiveInstanceId(document);
        var states = document.InstanceUiStates ?? new Dictionary<string, InstanceUiState>();
        var current = states.GetValueOrDefault(target) ?? new InstanceUiState(null, null, null, null);
        states[target] = update(current);
        WriteDocument(document with { InstanceUiStates = states });
    }

    private static Dictionary<string, InstanceUiState> WithInstanceState(
        Dictionary<string, InstanceUiState>? states,
        string instanceId,
        InstanceUiState state)
    {
        var updated = states ?? new Dictionary<string, InstanceUiState>();
        updated[instanceId] = state;
        return updated;
    }

    private static string NewInstanceId() => Ulid.NewUlid().ToString().ToLowerInvariant();

    private SettingsDocument ReadDocument()
    {
        try
        {
            var path = SettingsPath();
            if (!File.Exists(path))
            {
                return new SettingsDocument(null, null);
            }

            return JsonSerializer.Deserialize<SettingsDocument>(File.ReadAllText(path), JsonOptions)
                ?? new SettingsDocument(null, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read desktop settings");
            return new SettingsDocument(null, null);
        }
    }

    private static void WriteDocument(SettingsDocument document)
    {
        var dir = SettingsDirectory();
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            SettingsPath(),
            JsonSerializer.Serialize(document, JsonOptions));
    }

    private static string SettingsDirectory()
    {
        var userScope = UserScope.Resolve(Environment.GetEnvironmentVariable("ELING_USER_SCOPE"));
        return userScope.ConfigDirectory;
    }

    private static string SettingsPath() => Path.Combine(SettingsDirectory(), FileName);

    private sealed record SettingsDocument(
        string? BackendUrl,
        WindowBounds? Window,
        WorkspaceGroupMode? WorkspaceGroupMode = null,
        bool? SidebarCollapsed = null,
        MemoryUiState? MemoryUi = null,
        WorkspaceSortState? WorkspaceSort = null,
        CodebaseUiState? CodebaseUi = null,
        bool? CloseToTray = null,
        List<ElingInstance>? Instances = null,
        string? ActiveInstanceId = null,
        Dictionary<string, InstanceUiState>? InstanceUiStates = null);

    public sealed record WindowBounds(
        double X,
        double Y,
        double Width,
        double Height,
        bool IsMaximized);

    public sealed record MemoryUiState(
        bool AllSelected,
        string[] SelectedRoots,
        string SelectedType,
        string Tier,
        bool GlobalIncluded);

    public sealed record WorkspaceSortState(
        WorkspaceSortKey Key,
        bool Flipped);

    /// <summary>Codebase page state: limit, active tab, running rebuild, and every open tab.</summary>
    public sealed record CodebaseUiState(
        int Limit,
        string? ActiveTabId,
        string? RebuildJobId,
        CodebaseTabState[] Tabs);

    /// <summary>One persisted search tab.</summary>
    public sealed record CodebaseTabState(
        string Id,
        string Query,
        string SearchScope,
        bool AllSelected,
        string[] SelectedRoots);

    /// <summary>Everything persisted per instance: each page's UI state, scoped to one instance id.</summary>
    public sealed record InstanceUiState(
        MemoryUiState? MemoryUi,
        WorkspaceSortState? WorkspaceSort,
        CodebaseUiState? CodebaseUi,
        WorkspaceGroupMode? WorkspaceGroupMode);
}