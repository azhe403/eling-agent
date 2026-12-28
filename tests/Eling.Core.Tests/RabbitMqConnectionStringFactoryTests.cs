using Eling.Core.Database;
using Xunit;

namespace Eling.Core.Tests;

/// <summary>
/// The RabbitMQ management endpoint round trip: host, port, user and password
/// survive build and parse, the default port is the management port, and an
/// edit with a blank password keeps the stored one.
/// </summary>
public sealed class RabbitMqConnectionStringFactoryTests
{
    [Fact]
    public void Build_Defaults_To_The_Management_Port()
    {
        var fields = new ManualConnectionFields("broker.internal", null, null, "guest", "p@ss:word", null);

        var connectionString = DatabaseConnectionStringFactory.Build(DatabaseProvider.RabbitMq, fields);

        var parsed = DatabaseConnectionStringFactory.Parse(DatabaseProvider.RabbitMq, connectionString);
        Assert.NotNull(parsed);
        Assert.Equal("broker.internal", parsed.Host);
        Assert.Equal(DatabaseConnectionStringFactory.DefaultRabbitMqPort, parsed.Port);
        Assert.Equal("guest", parsed.Username);
        Assert.Equal("p@ss:word", parsed.Password);
    }

    [Fact]
    public void Update_With_Blank_Password_Keeps_The_Stored_One()
    {
        var stored = DatabaseConnectionStringFactory.Build(
            DatabaseProvider.RabbitMq,
            new ManualConnectionFields("broker.internal", 15673, null, "guest", "s3cret", null));

        var updated = DatabaseConnectionStringFactory.Update(
            DatabaseProvider.RabbitMq,
            stored,
            new ManualConnectionFields("other.internal", null, null, null, null, null));

        var parsed = DatabaseConnectionStringFactory.Parse(DatabaseProvider.RabbitMq, updated);
        Assert.NotNull(parsed);
        Assert.Equal("other.internal", parsed.Host);
        Assert.Equal(15673, parsed.Port);
        Assert.Equal("s3cret", parsed.Password);
    }
}
