using Eling.Core.Database.SqlFiles;

namespace Eling.Core.Tests;

public sealed class SqlFileStoreTests
{
    private static SqlFileStore NewStore()
    {
        var dir = Path.Combine(Path.GetTempPath(), "eling-sql-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new SqlFileStore(Path.Combine(dir, "sql-files.json"));
    }

    [Fact]
    public void NextName_StartsAtOne()
    {
        Assert.Equal("New SQL 1", SqlFileStore.NextName([]));
    }

    [Fact]
    public void NextName_ReusesGaps()
    {
        Assert.Equal("New SQL 2", SqlFileStore.NextName(["New SQL 1", "New SQL 3"]));
    }

    [Fact]
    public async Task Create_UsesGeneratedName_AndListReturnsIt()
    {
        var store = NewStore();
        var created = await store.CreateAsync("", "SELECT 1", "mysql", null);

        Assert.Equal("New SQL 1", created.Name);
        Assert.Equal(1, created.Version);
        var all = await store.ListAsync();
        Assert.Single(all);
        Assert.Equal(created.Id, all[0].Id);
    }

    [Fact]
    public async Task Update_IncrementsVersion_AndPersists()
    {
        var store = NewStore();
        var created = await store.CreateAsync("Report", "SELECT 1", null, null);

        var updated = await store.UpdateAsync(created.Id, 1, "Report", "SELECT 2", null, null);

        Assert.Equal(2, updated.Version);
        var reread = await store.GetAsync(created.Id);
        Assert.Equal("SELECT 2", reread!.Sql);
    }

    [Fact]
    public async Task Update_WithStaleVersion_Throws()
    {
        var store = NewStore();
        var created = await store.CreateAsync("Report", "SELECT 1", null, null);
        await store.UpdateAsync(created.Id, 1, "Report", "SELECT 2", null, null);

        await Assert.ThrowsAsync<SqlFileVersionConflictException>(
            () => store.UpdateAsync(created.Id, 1, "Report", "SELECT 3", null, null));
    }

    [Fact]
    public async Task Delete_RemovesTheFile()
    {
        var store = NewStore();
        var created = await store.CreateAsync("Temp", "SELECT 1", null, null);

        Assert.True(await store.DeleteAsync(created.Id));
        Assert.Empty(await store.ListAsync());
        Assert.False(await store.DeleteAsync(created.Id));
    }
}
