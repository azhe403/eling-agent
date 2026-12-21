using Eling.Core.Scope;
using Xunit;

namespace Eling.Core.Tests;

public class LegacyIndexCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-legacy-idx-" + Guid.NewGuid().ToString("N"));

    public LegacyIndexCleanerTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Clean_RemovesTheDatabaseAndItsSidecars_WhenNothingHoldsIt()
    {
        var db = Path.Combine(_root, "docs.db");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.WriteAllText(db + suffix, "x");

        var result = LegacyIndexCleaner.Clean([db]);

        Assert.Equal(3, result.DeletedFiles);
        Assert.Equal(0, result.LockedDatabases);
        Assert.False(File.Exists(db));
        Assert.False(File.Exists(db + "-wal"));
        Assert.False(File.Exists(db + "-shm"));
    }

    [Fact]
    public void Clean_LeavesADatabaseAnotherProcessHolds()
    {
        var db = Path.Combine(_root, "docs.db");
        File.WriteAllText(db, "x");
        File.WriteAllText(db + "-wal", "x");

        using (new FileStream(db, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = LegacyIndexCleaner.Clean([db]);

            Assert.Equal(0, result.DeletedFiles);
            Assert.Equal(1, result.LockedDatabases);
        }

        Assert.True(File.Exists(db));
        Assert.True(File.Exists(db + "-wal"));
    }

    [Fact]
    public void Clean_IgnoresAMissingDatabase()
    {
        var result = LegacyIndexCleaner.Clean([Path.Combine(_root, "absent.db")]);

        Assert.Equal(new LegacyIndexCleanResult(0, 0, 0), result);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
