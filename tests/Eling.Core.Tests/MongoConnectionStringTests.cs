using Eling.Core.Database;
using Eling.Core.Database.Adapters;

namespace Eling.Core.Tests;

public sealed class MongoConnectionStringTests
{
    private static ManualConnectionFields Fields(
        string? host = "db.local", int? port = null, string? database = null, string? username = null, string? password = null) =>
        new(host, port, database, username, password, null);

    private static ManualConnectionFields Parse(string value) =>
        Assert.IsType<ManualConnectionFields>(DatabaseConnectionStringFactory.Parse(DatabaseProvider.MongoDb, value));

    [Fact]
    public void Build_RoundTripsAwkwardCredentials_AndUsesTheDefaultPort()
    {
        var built = DatabaseConnectionStringFactory.Build(
            DatabaseProvider.MongoDb, Fields(database: "shop", username: "us:er", password: "p@ss:w/rd%?"));
        Assert.Equal(Fields("db.local", 27017, "shop", "us:er", "p@ss:w/rd%?"), Parse(built));
        Assert.Contains("authSource=admin", built);
    }

    [Fact]
    public void Build_WithoutAnAccount_NamesNoAuthSource() =>
        Assert.DoesNotContain("authSource", DatabaseConnectionStringFactory.Build(DatabaseProvider.MongoDb, Fields()));

    [Theory]
    [InlineData(null, 1, null)]
    [InlineData("a/b", 1, null)]
    [InlineData("a@b", 1, null)]
    [InlineData("host", 70000, null)]
    [InlineData("host", 1, "a/b")]
    [InlineData("host", 1, "db?tls=false")]
    public void Build_RefusesFieldsThatWouldShiftTheUrl(string? host, int port, string? database) =>
        Assert.Throws<ArgumentException>(() =>
            DatabaseConnectionStringFactory.Build(DatabaseProvider.MongoDb, Fields(host, port, database)));

    [Fact]
    public void Update_KeepsPasswordOptionsAndMembers_WhenOnlyTheDatabaseChanges()
    {
        const string stored = "mongodb://me:secret@a:27017,b:27018/old?replicaSet=rs0&authSource=users&tls=true";
        var updated = DatabaseConnectionStringFactory.Update(
            DatabaseProvider.MongoDb, stored, Fields("a", 27017, "new", "me"));

        Assert.Contains("me:secret@a", updated);
        Assert.Contains("b:27018/new", updated);
        Assert.Contains("replicaSet=rs0", updated);
        Assert.Contains("authSource=users", updated);
        Assert.Contains("tls=true", updated);
    }

    [Fact]
    public void Update_BlankDatabaseClearsIt_AndANewHostReplacesTheMembers()
    {
        var updated = DatabaseConnectionStringFactory.Update(
            DatabaseProvider.MongoDb, "mongodb://a:27017,b:27017/old", Fields("c", 27020));
        Assert.Equal(Fields("c", 27020), Parse(updated));
    }

    [Fact]
    public void Update_KeepsTheSrvScheme()
    {
        const string stored = "mongodb+srv://me:secret@cluster.example.net/shop";
        var fields = Parse(stored);
        var updated = DatabaseConnectionStringFactory.Update(DatabaseProvider.MongoDb, stored, fields with { Password = null });
        Assert.StartsWith("mongodb+srv://me:secret@cluster.example.net/shop", updated);
        Assert.DoesNotContain("27017", updated);
    }

    [Fact]
    public void Parse_AnotherScheme_IsNull() =>
        Assert.Null(DatabaseConnectionStringFactory.Parse(DatabaseProvider.MongoDb, "http://localhost:27017"));

    [Fact]
    public void SqlAdapter_IsRefused_NamingTheMongoTools()
    {
        var connection = DatabaseConnection.Create(
            "m", DatabaseProvider.MongoDb, "mongodb://localhost", DatabaseEnvironment.Development);
        var ex = Assert.Throws<NotSupportedException>(() => DatabaseAdapterFactory.CreateAdapter(connection));
        Assert.Contains("mongo_find", ex.Message);
    }
}
