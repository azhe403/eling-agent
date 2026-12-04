using Eling.Core.Docs.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Eling.Core.Tests;

public sealed class SqliteDocsIndexAutoVacuumTests
{
    [Fact]
    public async Task NewIndex_UsesFullAutoVacuum()
    {
        var path = Path.Combine(Path.GetTempPath(), "eling-docs-av-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var index = new SqliteDocsIndex(path);
            await index.GetPolicyAsync();

            long mode;
            await using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA auto_vacuum;";
                mode = Convert.ToInt64(await command.ExecuteScalarAsync());
            }

            Assert.Equal(1L, mode);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var candidate = path + suffix;
                try { if (File.Exists(candidate)) File.Delete(candidate); }
                catch (IOException ex) { TestLogs.Log("test cleanup: delete temp db file failed", ex); }
            }
        }
    }
}
