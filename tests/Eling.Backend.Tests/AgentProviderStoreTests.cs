using System.Text.Json;
using Eling.Backend.Agent;
using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

public sealed class AgentProviderStoreTests : IDisposable
{
    private const string LegacyJson =
        """{"baseUrl":"http://127.0.0.1:11434/v1","model":"qwen3","apiKey":"legacy-secret","modelsCached":["qwen3","llama4"]}""";

    private readonly string _dir = Directory.CreateTempSubdirectory("eling-providers-").FullName;

    private string FilePath => Path.Combine(_dir, "agent-providers.json");

    private string LegacyPath => Path.Combine(_dir, "agent-provider.json");

    [Fact]
    public void FirstLoad_ImportsTheLegacyProvider_AndLeavesItsFileAlone()
    {
        File.WriteAllText(LegacyPath, LegacyJson);

        var imported = Assert.Single(NewStore().GetList().Profiles);

        Assert.Equal("Default", imported.Name);
        Assert.Equal(LlmProviderKind.Api, imported.Kind);
        Assert.True(imported.Enabled);
        Assert.Equal("http://127.0.0.1:11434/v1", imported.BaseUrl);
        Assert.Equal("qwen3", imported.Model);
        Assert.Equal("legacy-secret", imported.ApiKey);
        Assert.Equal(["qwen3", "llama4"], imported.ModelsCached);
        Assert.Equal(LegacyJson, File.ReadAllText(LegacyPath));

        // The second load reads the new file, also after an older process changed the old one.
        File.WriteAllText(LegacyPath, """{"baseUrl":"http://other/v1"}""");
        Assert.Equal(imported.Id, Assert.Single(NewStore().GetList().Profiles).Id);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("""{"baseUrl":"","model":null,"apiKey":""}""")]
    public void UnusableLegacyFile_StartsEmpty_AndIsKept(string legacy)
    {
        File.WriteAllText(LegacyPath, legacy);

        var store = NewStore();
        Assert.Empty(store.GetList().Profiles);
        store.Create(Api("Gateway"));

        Assert.Equal(legacy, File.ReadAllText(LegacyPath));
        Assert.Single(NewStore().GetList().Profiles);
    }

    [Fact]
    public void AnEmptiedList_DoesNotImportTheLegacyProviderAgain()
    {
        File.WriteAllText(LegacyPath, LegacyJson);
        var store = NewStore();
        Assert.True(store.Delete(store.GetList().Profiles[0].Id));

        Assert.Empty(NewStore().GetList().Profiles);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("")]
    [InlineData("""{"version":2,"profiles":[]}""")]
    [InlineData("""{"version":1,"profiles":[{"name":"No id"}]}""")]
    [InlineData("""{"version":1,"profiles":[{"id":"01jz0000000000000000000000","name":"New","kind":"future-kind"}]}""")]
    public void AnUnreadableFile_IsNeverOverwritten(string content)
    {
        File.WriteAllText(LegacyPath, LegacyJson);
        File.WriteAllText(FilePath, content);
        var store = NewStore();

        Assert.Empty(store.GetList().Profiles);
        Assert.Throws<ProviderStoreException>(() => store.Create(Api("Gateway")));
        Assert.Throws<ProviderStoreException>(() => store.Update("http://x/v1", null, null));
        Assert.Throws<ProviderStoreException>(() => store.SetClaudeCodeEnabled(true));
        Assert.Equal(content, File.ReadAllText(FilePath));

        // Repairing the file is enough; no restart is needed.
        File.WriteAllText(FilePath, """{"version":1,"profiles":[{"id":"01jz0000000000000000000000","name":"Repaired"}]}""");
        var repaired = Assert.Single(store.GetList().Profiles);
        Assert.Equal("Repaired", repaired.Name);
        Assert.Equal(LlmProviderKind.Api, repaired.Kind);
        Assert.True(repaired.Enabled);
        store.Create(Api("Gateway"));
    }

    [Fact]
    public void AFailedSave_ReachesTheCaller_AndChangesNothing()
    {
        var blocked = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        var store = new ProviderStore(blocked, NullLogger<ProviderStore>.Instance);

        Assert.Throws<ProviderStoreException>(() => store.Create(Api("Gateway")));
        Assert.Throws<ProviderStoreException>(() => store.Update("http://x/v1", null, "secret-key"));
        Assert.Empty(store.GetList().Profiles);
    }

    [Fact]
    public void AChangeByAnotherProcess_IsSeen_AndNotUndone()
    {
        var first = NewStore();
        var second = NewStore();
        first.Create(Api("One"));
        second.Create(Api("Two"));
        first.Create(Api("Three"));

        Assert.Equal(["One", "Two", "Three"], second.GetList().Profiles.Select(p => p.Name));
    }

    [Fact]
    public async Task ParallelChanges_AreAllKept()
    {
        var store = NewStore();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => store.Create(Api($"Provider {i}")))));

        Assert.Equal(20, NewStore().GetList().Profiles.Select(p => p.Id).Distinct().Count());
        Assert.Equal([FilePath, FilePath + ".lock"], Directory.GetFiles(_dir).Order());
    }

    [Fact]
    public async Task ParallelChanges_OfTwoProcesses_AreAllKept()
    {
        // The names have one length, so only the content tells one version of the file from another.
        var stores = new[] { NewStore(), NewStore() };
        await Task.WhenAll(stores.Select((store, index) => Task.Run(() =>
        {
            for (var i = 10; i < 50; i++)
            {
                store.Create(Api($"P{index}{i}"));
            }
        })));

        var list = NewStore().GetList();
        Assert.Equal(80, list.Profiles.Count);
        Assert.Equal(80, list.Revision);
        Assert.All(stores, store => Assert.Equal(80, store.GetList().Profiles.Count));
    }

    [Fact]
    public async Task TwoProcesses_ImportTheLegacyProviderOnce()
    {
        for (var round = 0; round < 30; round++)
        {
            var dir = Directory.CreateDirectory(Path.Combine(_dir, $"round-{round}")).FullName;
            File.WriteAllText(Path.Combine(dir, "agent-provider.json"), LegacyJson);
            using var barrier = new Barrier(2);
            var ids = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    barrier.SignalAndWait();
                    return new ProviderStore(dir, NullLogger<ProviderStore>.Instance).GetList().Profiles.Single().Id;
                },
                TaskCreationOptions.LongRunning)));
            Assert.Equal(ids[0], ids[1]);
        }
    }

    [Fact]
    public void AFileLockedByAnotherProcess_EndsInAClearError()
    {
        var store = NewStore();
        store.Create(Api("One"));
        using (new FileStream(FilePath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = Assert.Throws<ProviderStoreException>(() => store.Create(Api("Two")));
            Assert.Contains("Another Eling process", error.Message);
            Assert.Single(store.GetList().Profiles);
        }

        store.Create(Api("Two"));
        Assert.Equal(2, NewStore().GetList().Profiles.Count);
    }

    [Theory]
    [InlineData("http://one/v1/other", true)]
    [InlineData("HTTP://ONE:80/v1", true)]
    [InlineData("https://one/v1", false)]
    [InlineData("http://one:81/v1", false)]
    [InlineData("http://one.example/v1", false)]
    public void AKey_StaysOnlyWithItsServer(string baseUrl, bool isKept)
    {
        var store = NewStore();
        var profile = store.Create(Api("One") with { ApiKey = "secret-key" });
        Assert.Equal(isKept ? "secret-key" : null, store.Update(profile.Id, new UpdateProviderProfileRequest(BaseUrl: baseUrl, ApiKey: ""))!.ApiKey);
        store.Update(profile.Id, new UpdateProviderProfileRequest(BaseUrl: "http://two/v1", ApiKey: "new-key"));
        Assert.Equal("new-key", store.GetList().Profiles[0].ApiKey);

        // The routes of older clients follow the same rule.
        store.Update("http://three/v1", null, null);
        Assert.Null(store.GetList().Profiles[0].ApiKey);
    }

    [Fact]
    public void TheFile_IsIndented_AndUsesTheWireNames()
    {
        var store = NewStore();
        store.SetClaudeCodeEnabled(true);
        store.Create(new CreateProviderProfileRequest("Claude", "claude-code"));

        var json = File.ReadAllText(FilePath);
        using var document = JsonDocument.Parse(json);
        Assert.Contains('\n', json);
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
        Assert.True(document.RootElement.GetProperty("claudeCodeEnabled").GetBoolean());
        var profile = document.RootElement.GetProperty("profiles")[0];
        Assert.Equal("claude-code", profile.GetProperty("kind").GetString());
        Assert.Equal(store.GetList().Profiles[0].Id.Value, profile.GetProperty("id").GetString());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
        }
    }

    [Fact]
    public void TheLegacyView_FollowsTheFirstEnabledApiProfile()
    {
        var store = NewStore();
        store.SetClaudeCodeEnabled(true);
        store.Create(new CreateProviderProfileRequest("Claude", "claude-code"));
        var one = store.Create(Api("One"));
        var two = store.Create(Api("Two"));
        Assert.Equal("http://One/v1", store.GetView().BaseUrl);

        store.Update(one.Id, new UpdateProviderProfileRequest(Enabled: false));
        Assert.Equal("http://Two/v1", store.GetView().BaseUrl);
        store.Update(null, "changed", null);
        Assert.Equal("changed", store.GetList().Find(two.Id)!.Model);

        // With none enabled it is the first one, enabled or not.
        store.Update(two.Id, new UpdateProviderProfileRequest(Enabled: false));
        Assert.Equal("http://One/v1", store.GetView().BaseUrl);
    }

    [Fact]
    public void ALegacyUpdate_CreatesAProfile_WhenThereIsNoApiProfile()
    {
        var store = NewStore();
        store.SetClaudeCodeEnabled(true);
        store.Create(new CreateProviderProfileRequest("default", "claude-code"));

        store.Update("http://x/v1", "m", "secret-key");

        Assert.Equal(["default", "Default 2"], store.GetList().Profiles.Select(p => p.Name));
        Assert.True(store.GetView().HasKey);
    }

    [Fact]
    public void TheTextOfAProfile_DoesNotShowTheKey()
    {
        var store = NewStore();
        var profile = store.Create(Api("One") with { ApiKey = "secret-key" });

        Assert.DoesNotContain("secret-key", profile.ToString());
        Assert.DoesNotContain("secret-key", store.GetList().ToString());
        Assert.DoesNotContain("secret-key", new ResolvedProvider(profile, null).ToString());
    }

    [Fact]
    public void ProviderIds_AreUlidStrings()
    {
        var id = LlmProviderId.NewId();
        Assert.Equal(id, LlmProviderId.Parse(id.Value.ToUpperInvariant()));
        Assert.False(LlmProviderId.TryParse("../etc", out _));
        Assert.Throws<ArgumentException>(() => new LlmProviderId("nope"));
        Assert.Equal($"\"{id}\"", JsonSerializer.Serialize(id));
        Assert.Equal(id, JsonSerializer.Deserialize<LlmProviderId>($"\"{id}\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LlmProviderId>("\"nope\""));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CreateProviderProfileRequest Api(string name) => new(name, "api", $"http://{name.Replace(" ", "")}/v1", "m");

    private ProviderStore NewStore() => new(_dir, NullLogger<ProviderStore>.Instance);
}
