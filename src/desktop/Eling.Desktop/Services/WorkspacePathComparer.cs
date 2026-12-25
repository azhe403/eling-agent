using System;

namespace Eling.Desktop.Services;

/// <summary>Compares workspace paths the way the usual file system of this OS does.</summary>
public static class WorkspacePathComparer
{
    /// <summary>On Linux "Proj" and "proj" are two folders, so their chats must not be mixed up.</summary>
    public static StringComparer Instance { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}
