using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerConfigStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-apikercfg-{Guid.NewGuid():N}");

    private ApikerConfigStore NewStore()
    {
        Directory.CreateDirectory(_root);
        return new ApikerConfigStore(new UserScope(_root), NullLogger<ApikerConfigStore>.Instance);
    }

    private string ConfigPath => Path.Combine(_root, "apiker", "config.json");

    [Fact]
    public void Defaults_AreThirtyAnd256KbAndFive()
    {
        var config = NewStore().GetConfig();

        Assert.Equal(30, config.DefaultTimeoutSeconds);
        Assert.Equal(262144, config.MaxResponseBodyBytes);
        Assert.Equal(5, config.MaxRedirects);
        Assert.False(config.RestrictToAllowedHosts);
        Assert.Empty(config.AllowedHosts);
        Assert.Empty(config.BlockedHosts);
        Assert.True(File.Exists(ConfigPath));
    }

    [Fact]
    public void Update_PersistsAndRoundTrips()
    {
        var store = NewStore();

        var next = store.Update(current => current with
        {
            MaxResponseBodyBytes = 1024,
            RestrictToAllowedHosts = true,
        });

        var after = NewStore().GetConfig();
        Assert.Equal(1024, after.MaxResponseBodyBytes);
        Assert.True(after.RestrictToAllowedHosts);
        Assert.NotEqual(default, next.UpdatedAt);
    }

    [Fact]
    public void QueryInPath_DefaultsToKeep()
    {
        Assert.Equal("keep", NewStore().GetConfig().QueryInPath);
    }

    [Fact]
    public void QueryInPath_OldFileWithoutTheField_ReadsKeep()
    {
        NewStore();
        File.WriteAllText(ConfigPath, "{ \"DefaultTimeoutSeconds\": 30, \"MaxResponseBodyBytes\": 262144, \"MaxRedirects\": 5, \"RestrictToAllowedHosts\": false, \"AllowedHosts\": [], \"BlockedHosts\": [], \"UpdatedAt\": \"2026-12-30T00:00:00Z\" }");

        Assert.Equal("keep", NewStore().GetConfig().QueryInPath);
    }

    [Fact]
    public void QueryInPath_FieldsPersistsAcrossReload()
    {
        NewStore().Update(current => current with { QueryInPath = "fields" });

        Assert.Equal("fields", NewStore().GetConfig().QueryInPath);
    }

    [Fact]
    public void ChangeToken_MovesWhenTheSettingIsSaved()
    {
        var store = NewStore();
        var before = store.ChangeToken();

        store.Update(current => current with { QueryInPath = "fields" });

        Assert.NotEqual(before, store.ChangeToken());
    }

    [Fact]
    public void CorruptConfig_FallsBack()
    {
        var store = NewStore();
        store.Update(current => current with { MaxRedirects = 2 });
        File.WriteAllText(ConfigPath, "{ bad");

        Assert.Equal(2, store.GetConfig().MaxRedirects);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
