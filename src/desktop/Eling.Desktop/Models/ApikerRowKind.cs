namespace Eling.Desktop.Models;

/// <summary>What a row of the Apiker tree stands for.</summary>
public enum ApikerRowKind
{
    /// <summary>The header of the requests that belong to no module.</summary>
    Playground,
    Module,
    Folder,
    Request
}
