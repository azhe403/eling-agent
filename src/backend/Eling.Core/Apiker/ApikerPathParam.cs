namespace Eling.Core.Apiker;

/// <summary>One query pair of a stored path. A null value is a bare name with no "=".</summary>
public sealed record ApikerPathParam
{
    public string Name { get; init; } = "";
    public string? Value { get; init; }
    /// <summary>True when the value is a {{key}} template the run fills in.</summary>
    public bool IsPlaceholder { get; init; }
}
