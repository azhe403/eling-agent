namespace Eling.Core.Apiker;

/// <summary>How one condition entry matches the active environment's name.</summary>
public enum ApikerMatchMode
{
    /// <summary>The names are the same. The default, so old data stays exact.</summary>
    Exact,
    /// <summary>The active name contains the entry.</summary>
    Contains,
    /// <summary>The active name starts with the entry.</summary>
    StartsWith,
    /// <summary>The active name ends with the entry.</summary>
    EndsWith,
}
