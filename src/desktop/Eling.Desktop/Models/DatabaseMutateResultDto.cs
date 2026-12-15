namespace Eling.Desktop.Models;

/// <summary>The outcome of one write statement.</summary>
public sealed record DatabaseMutateResultDto(
    int AffectedRows,
    bool Truncated)
{
    public string Summary => Truncated
        ? $"{AffectedRows} rows affected (capped; more were changed)"
        : $"{AffectedRows} rows affected";
}
