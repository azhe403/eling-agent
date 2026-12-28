namespace Eling.Core.Database;

/// <summary>
/// A management API call failed: either the broker answered with an error
/// status (<see cref="Status"/> is set) or it could not be reached (null).
/// The detail is safe to show a caller; it never carries credentials.
/// </summary>
public sealed class RabbitMqApiException : Exception
{
    public RabbitMqApiException(int? status, string detail)
        : base(detail)
    {
        Status = status;
        Detail = detail;
    }

    public int? Status { get; }

    public string Detail { get; }
}
