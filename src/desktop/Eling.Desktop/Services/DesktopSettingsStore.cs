using System;
using System.IO;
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

    public WorkspaceGroupMode GetWorkspaceGroupMode()
    {
        try
        {
            return ReadDocument()?.WorkspaceGroupMode is { } mode &&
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

    public void SetWorkspaceGroupMode(WorkspaceGroupMode mode)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { WorkspaceGroupMode = mode });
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

    public MemoryUiState? GetMemoryUiState()
    {
        try
        {
            return ReadDocument()?.MemoryUi;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read memory UI state");
            return null;
        }
    }

    public void SetMemoryUiState(MemoryUiState state)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { MemoryUi = state });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save memory UI state");
        }
    }

    public WorkspaceSortState GetWorkspaceSort()
    {
        try
        {
            return ReadDocument()?.WorkspaceSort ?? new WorkspaceSortState(WorkspaceSortKey.Name, false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read workspace sort");
            return new WorkspaceSortState(WorkspaceSortKey.Name, false);
        }
    }

    public void SetWorkspaceSort(WorkspaceSortState state)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { WorkspaceSort = state });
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
    public CodebaseUiState? GetCodebaseUiState()
    {
        try
        {
            return ReadDocument()?.CodebaseUi;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read codebase UI state");
            return null;
        }
    }

    public void SetCodebaseUiState(CodebaseUiState state)
    {
        try
        {
            var current = ReadDocument();
            WriteDocument(current with { CodebaseUi = state });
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
        bool? CloseToTray = null);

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
}