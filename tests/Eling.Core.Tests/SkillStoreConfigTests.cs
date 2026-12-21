using Eling.Core.Skill;
using Eling.Core.Skill.Store;

using Xunit;

namespace Eling.Core.Tests;

public sealed class SkillStoreConfigTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-store-config-" + Guid.NewGuid().ToString("N"));

    private string ConfigPath => Path.Combine(_root, "skill-store.json");

    private SkillStoreConfigStore NewStore() => new(ConfigPath);

    [Fact]
    public async Task Repositories_round_trip_and_reject_duplicate_keys()
    {
        var store = NewStore();
        await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));

        var listed = await store.ListAsync();
        var only = Assert.Single(listed);
        Assert.Equal("official", only.Key);
        Assert.True(only.Enabled);

        await Assert.ThrowsAsync<Eling.Core.Skill.Storage.SkillConflictException>(() =>
            store.AddAsync(new SkillStoreRepository("official", "https://example.com/other.git")));

        // The same URL under another key is the same repository - refused.
        await Assert.ThrowsAsync<Eling.Core.Skill.Storage.SkillConflictException>(() =>
            store.AddAsync(new SkillStoreRepository("mirror", "https://example.com/skills.git/")));
    }

    [Fact]
    public async Task EnsureCanAdd_refuses_a_configured_key_or_url_and_writes_nothing()
    {
        var store = NewStore();
        await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));

        await Assert.ThrowsAsync<Eling.Core.Skill.Storage.SkillConflictException>(() =>
            store.EnsureCanAddAsync(new SkillStoreRepository("official", "https://example.com/other.git")));
        await Assert.ThrowsAsync<Eling.Core.Skill.Storage.SkillConflictException>(() =>
            store.EnsureCanAddAsync(new SkillStoreRepository("mirror", "https://example.com/skills.git/")));

        await store.EnsureCanAddAsync(new SkillStoreRepository("fresh", "https://example.com/fresh.git"));
        Assert.Single(await store.ListAsync());
    }

    [Fact]
    public async Task Remove_drops_the_entry()
    {
        var store = NewStore();
        await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));

        Assert.True(await store.RemoveAsync("official"));
        Assert.Empty(await store.ListAsync());
        Assert.False(await store.RemoveAsync("official"));
    }

    [Fact]
    public async Task Update_replaces_an_entry()
    {
        var store = NewStore();
        await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));

        await store.UpdateAsync(new SkillStoreRepository("official", "https://example.com/skills.git", Ref: "stable", Enabled: false));

        var updated = Assert.Single(await store.ListAsync());
        Assert.Equal("stable", updated.Ref);
        Assert.False(updated.Enabled);
    }

    [Theory]
    [InlineData("Bad_Key", "https://example.com/skills.git")]
    [InlineData("official", "ftp://example.com/skills.git")]
    [InlineData("official", "")]
    public async Task Invalid_key_or_url_is_rejected(string key, string url)
    {
        var store = NewStore();

        await Assert.ThrowsAsync<SkillValidationException>(() =>
            store.AddAsync(new SkillStoreRepository(key, url)));
    }

    [Fact]
    public async Task Source_provider_exposes_only_existing_enabled_caches()
    {
        var store = NewStore();
        await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));
        var provider = new SkillStoreSourceProvider(store);
        Assert.Empty(provider.GetSources());

        Directory.CreateDirectory(store.ResolveCachePath("official"));

        var source = Assert.Single(provider.GetSources());
        Assert.Equal("store-official", source.Key);
        Assert.Equal("store:official", source.Upstream);
        Assert.Equal(store.ResolveCachePath("official"), source.RootPath);
    }

    [Fact]
    public void Cache_root_is_a_sibling_of_the_config_file()
    {
        var store = NewStore();

        Assert.Equal(Path.Combine(_root, "skill-store", "official"), store.ResolveCachePath("official"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException ex)
        {
            _ = ex.Message;
        }
    }
}
