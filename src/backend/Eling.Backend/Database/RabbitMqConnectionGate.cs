using Eling.Core.Database;

namespace Eling.Backend.Database;

/// <summary>The checks every RabbitMQ route and tool runs before it touches the broker.</summary>
public static class RabbitMqConnectionGate
{
    /// <summary>Returns the connection when it exists and is RabbitMQ; otherwise throws the refusal.</summary>
    /// <exception cref="KeyNotFoundException">No connection has this id.</exception>
    /// <exception cref="InvalidOperationException">The connection is another provider.</exception>
    /// <summary>The refusal a person's answer gives: a denial, or a request nobody answered in time.</summary>
    public static string ApprovalRefusal(RabbitMqApprovalOutcome outcome) =>
        outcome.Expired
            ? "the approval request expired before anyone answered"
            : "the approval request was denied";

    public static DatabaseConnection Require(DatabaseConnection? row, string operation) =>

        row switch
        {
            null => throw new KeyNotFoundException("connection not found"),
            { Provider: not DatabaseProvider.RabbitMq } => throw new InvalidOperationException(RabbitMqRequirement.NotRabbitMq(row, operation)),
            _ => row,
        };
}
