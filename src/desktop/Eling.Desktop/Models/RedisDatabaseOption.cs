namespace Eling.Desktop.Models;

/// <summary>One logical database in the selector.</summary>
public sealed record RedisDatabaseOption(
    int Index,
    string Label);
