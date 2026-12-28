using Eling.Core.Database;
using Eling.Core.Database.Adapters;
using Xunit;

namespace Eling.Core.Tests;

/// <summary>
/// A RabbitMQ connection has no SQL adapter. Any SQL-facing path that reaches the
/// factory must get a message that names the rmq_* tools, not a generic failure.
/// </summary>
public sealed class RabbitMqAdapterRefusalTests
{
    [Fact]
    public void Adapter_Factory_Refuses_RabbitMq_With_A_Pointer_To_The_rmq_Tools()
    {
        var connection = DatabaseConnection.Create(
            "broker", DatabaseProvider.RabbitMq, "http://guest:s3cret@broker.internal:15672/", DatabaseEnvironment.Development);

        var error = Assert.Throws<NotSupportedException>(() => DatabaseAdapterFactory.CreateAdapter(connection));

        Assert.Contains("is a RabbitMQ broker", error.Message);
        Assert.Contains("rmq_list", error.Message);
        Assert.DoesNotContain("s3cret", error.Message);
    }
}
