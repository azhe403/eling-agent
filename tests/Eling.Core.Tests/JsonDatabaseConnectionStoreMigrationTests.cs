using Eling.Core.Database;

namespace Eling.Core.Tests;

/// <summary>
/// ReadOnly used to be a fourth Environment value. Files written by the old
/// build still carry it, and they must load as Development plus the flag -
/// never as an unreadable registry, which would silently hide every connection.
/// </summary>
public sealed class JsonDatabaseConnectionStoreMigrationTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "eling-db-migrate-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static string Row(string id, string name, string environment) => $$"""
        {
          "id": "{{id}}",
          "name": "{{name}}",
          "provider": 0,
          "connectionString": "Data Source={{id}}.db",
          "environment": {{environment}},
          "allowAgentMutations": false,
          "requireApprovalForMutations": true,
          "createdAt": "2026-01-01T00:00:00+00:00",
          "lastConnectedAt": null
        }
        """;

    [Fact]
    public async Task LegacyReadOnlyEnvironment_LoadsAsDevelopmentWithTheFlag()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "databases.json");
        File.WriteAllText(
            path,
            "[\n" + Row("ordinal", "old-ordinal", "3") + ",\n" + Row("named", "old-name", "\"ReadOnly\"") + "\n]");

        using var store = new JsonDatabaseConnectionStore(path);
        var rows = await store.ListAsync();

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(DatabaseEnvironment.Development, row.Environment);
            Assert.True(row.ReadOnly);
        });
    }

    [Fact]
    public async Task AnOrdinaryEnvironment_KeepsItsValueAndStaysWritable()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "databases.json");
        File.WriteAllText(path, "[\n" + Row("stg", "staging", "1") + "\n]");

        using var store = new JsonDatabaseConnectionStore(path);
        var row = Assert.Single(await store.ListAsync());

        Assert.Equal(DatabaseEnvironment.Staging, row.Environment);
        Assert.False(row.ReadOnly);
    }
}
