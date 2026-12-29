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

    /// <summary>Drops one instance's saved UI state when that instance is removed.</summary>
    public void RemoveInstanceUiState(string instanceId)
    {
        try
        {
            var current = ReadMigratedDocument(out var readFailed);
            if (readFailed || current.InstanceUiStates is null)
            {
                return;
            }

            var remaining = current.InstanceUiStates
                .Where(pair => !string.Equals(pair.Key, instanceId, StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            WriteDocument(current with { InstanceUiStates = remaining });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to remove instance UI state");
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
            var current = ReadMigratedDocument(out var readFailed);
            if (readFailed)
            {
                // Writing from a defaults document would silently drop the other pages' state.
                return;
            }

            // Merge field by field: a page saving one field never clears the others.
            var stored = current.InstanceUiStates?.GetValueOrDefault(instanceId);
            var merged = new InstanceUiState(
                state.MemoryUi ?? stored?.MemoryUi,
                state.WorkspaceSort ?? stored?.WorkspaceSort,
                state.CodebaseUi ?? stored?.CodebaseUi,
                state.WorkspaceGroupMode ?? stored?.WorkspaceGroupMode);
            WriteDocument(current with
            {
                InstanceUiStates = WithInstanceState(current.InstanceUiStates, instanceId, merged),
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save instance UI state");
        }
    }

    /// <summary>Whether the Elasticsearch index list folds dated indices into one row per family.</summary>
    public bool GetEsGroupByDate()
    {
        try
        {
            return ReadDocument()?.EsGroupByDate ?? false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read Elasticsearch grouping");
            return false;
        }
    }

    public void SetEsGroupByDate(bool grouped)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { EsGroupByDate = grouped });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save Elasticsearch grouping");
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

    /// <summary>False when the choice could not be written.</summary>
    public bool SetCloseToTray(bool enabled)
    {
        var isSaved = false;
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { CloseToTray = enabled });
            isSaved = true;
            logger.LogInformation("Close-to-tray set to {Enabled}", enabled);
            CloseToTrayChanged?.Invoke(enabled);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save close-to-tray setting");
        }

        return isSaved;
    }

    /// <summary>Opt-in for native OS toasts; off until the person turns it on.</summary>
    public bool GetOsToastEnabled()
    {
        try
        {
            return ReadDocument()?.OsToastEnabled ?? false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read the OS toast setting");
            return false;
        }
    }

    /// <summary>Raised after the OS toast choice is written: the bell menu and Settings both show it.</summary>
    public event Action<bool>? OsToastEnabledChanged;

    /// <summary>False when the choice could not be written.</summary>
    public bool SetOsToastEnabled(bool enabled)
    {
        var isSaved = false;
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { OsToastEnabled = enabled });
            isSaved = true;
            logger.LogInformation("OS toasts set to {Enabled}", enabled);
            OsToastEnabledChanged?.Invoke(enabled);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save the OS toast setting");
        }

        return isSaved;
    }

    /// <summary>New chats run tools without asking. Off, so they ask, until the person turns it on.</summary>
    public bool GetAutoApprovalForNewChats()
    {
        try
        {
            return ReadDocument()?.AutoApprovalForNewChats ?? false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read the default approval mode");
            return false;
        }
    }

    /// <summary>False when the choice could not be written.</summary>
    public bool SetAutoApprovalForNewChats(bool isAuto)
    {
        var isSaved = false;
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { AutoApprovalForNewChats = isAuto });
            isSaved = true;
            logger.LogInformation("Default approval mode for new chats set to auto={IsAuto}", isAuto);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save the default approval mode");
        }

        return isSaved;
    }

    /// <summary>The Start/Restart confirmation; on until the person turns it off.</summary>
    public bool GetAskBeforeRestart()
    {
        try
        {
            return ReadDocument()?.AskBeforeRestart ?? true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read the restart confirmation setting");
            return true;
        }
    }

    public void SetAskBeforeRestart(bool ask)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { AskBeforeRestart = ask });
            logger.LogInformation("Ask before restart set to {Ask}", ask);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save the restart confirmation setting");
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
    private SettingsDocument ReadMigratedDocument() => ReadMigratedDocument(out _);

    private SettingsDocument ReadMigratedDocument(out bool readFailed)
    {
        var document = ReadDocument(out readFailed);
        if (readFailed)
        {
            // Never migrate over - and overwrite - a file that failed to parse.
            return document;
        }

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

    private SettingsDocument ReadDocument() => ReadDocument(out _);

    private SettingsDocument ReadDocument(out bool readFailed)
    {
        readFailed = false;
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
            readFailed = true;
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
        Dictionary<string, InstanceUiState>? InstanceUiStates = null,
        bool? OsToastEnabled = null,
        bool? AskBeforeRestart = null,
        bool? AutoApprovalForNewChats = null,
        bool? EsGroupByDate = null);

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