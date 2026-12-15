namespace Eling.Desktop.Models;

/// <summary>
/// A database call that keeps the backend's own error text. The SQL editor has
/// to show why a statement failed ("mutations not allowed on read-only
/// connection", the provider's SQL error), so unlike the older client methods
/// this one does not collapse a failure into null.
/// </summary>
public sealed record DatabaseCallResult<T>(
    T? Data,
    string? Error)
{
    public bool IsSuccess => Error is null && Data is not null;

    public static DatabaseCallResult<T> Ok(T data) => new(data, null);

    public static DatabaseCallResult<T> Fail(string error) => new(default, error);
}
