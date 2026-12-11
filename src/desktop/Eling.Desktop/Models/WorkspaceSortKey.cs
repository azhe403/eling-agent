namespace Eling.Desktop.Models;

/// <summary>
/// The order the workspaces list can be read in. Mirrors the dashboard's six
/// sort keys: the registry's own order answers no question a reader has.
/// </summary>
public enum WorkspaceSortKey
{
    Name,
    Active,
    Status,
    Memory,
    Cpu,
    Indexed,
}
