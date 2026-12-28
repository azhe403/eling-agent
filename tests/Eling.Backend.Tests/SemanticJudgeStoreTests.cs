using System.Text.Json;
using Eling.Backend.Agent;
using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;
using Eling.Backend.Judging;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The judge points at a saved AI provider, so these tests care about three things: the key stays
/// with the provider and never reaches the judge view, a removed or disabled provider reads as
/// "not configured", and an older file moves into a provider once without losing anything.
/// </summary>
public sealed class SemanticJudgeStoreTests : IDisposable
{
    private const string BaseUrl = "https://example.test/v1";
    private const string Key = "secret-value";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-judge-{Guid.NewGuid():N}");

    private string ConfigPath => Path.Combine(_root, "config", "semantic-judge.json");

    private ProviderStore NewProviders()
    {
        Directory.CreateDirectory(_root);
        return new ProviderStore(_root, NullLogger<ProviderStore>.Instance);
    }

    private SemanticJudgeStore NewStore(ProviderStore? providers = null)
    {
        Directory.CreateDirectory(_root);
        return new SemanticJudgeStore(new UserScope(_root), providers ?? NewProviders(), NullLogger<SemanticJudgeStore>.Instance);
    }

    private static string AddApiProvider(ProviderStore providers, string name = "Judge provider") =>
        providers.Create(new CreateProviderProfileRequest(
            Name: name,
            Kind: ProviderKindWire.Api,
            BaseUrl: BaseUrl,
            Model: "chat-model",
            ApiKey: Key,
            Enabled: true)).Id.Value;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    [Fact]
    public void GetView_FreshStore_IsOffAndNotConfigured()
    {
        var view = NewStore().GetView();

        Assert.False(view.Enabled);
        Assert.False(view.IsConfigured);
        Assert.NotNull(view.Problem);
    }

    [Fact]
    public void Update_SavesProviderAndModel_AndTheViewNeverCarriesTheKey()
    {
        var providers = NewProviders();
        var id = AddApiProvider(providers);
        var store = NewStore(providers);

        var view = store.Update(enabled: true, providerId: id, model: "judge-1");

        Assert.True(view.IsConfigured);
        Assert.Equal(id, view.ProviderId);
        Assert.Equal("Judge provider", view.ProviderName);
        Assert.Equal("api", view.ProviderKind);
        Assert.Equal("judge-1", view.Model);
        Assert.DoesNotContain(Key, JsonSerializer.Serialize(view));
        // The view has no key member at all, so nothing can leak it by accident.
        Assert.DoesNotContain(
            typeof(SemanticJudgeView).GetProperties(),
            property => property.Name.Contains("ApiKey", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Update_ReferencesAnUnknownProvider_IsRefused()
    {
        var store = NewStore();

        Assert.Throws<ProviderRequestException>(() => store.Update(providerId: LlmProviderId.NewId().Value));
    }

    [Fact]
    public void Update_ModelReadingAsAFlag_IsRefused()
    {
        var store = NewStore();

        Assert.Throws<ProviderRequestException>(() => store.Update(model: "--tools"));
    }

    [Fact]
    public void Update_TimeoutBelowOneSecond_IsRefused()
    {
        var store = NewStore();

        Assert.Throws<ProviderRequestException>(() => store.Update(timeoutSeconds: 0));
    }

    [Fact]
    public void ActiveTarget_Disabled_IsNull()
    {
        var providers = NewProviders();
        var store = NewStore(providers);
        store.Update(enabled: false, providerId: AddApiProvider(providers), model: "judge-1");

        Assert.Null(store.ActiveTarget());
    }

    [Fact]
    public void ActiveTarget_EnabledAndComplete_ReturnsTheProviderAndModel()
    {
        var providers = NewProviders();
        var id = AddApiProvider(providers);
        var store = NewStore(providers);
        store.Update(enabled: true, providerId: id, model: "judge-1", timeoutSeconds: 7);

        var target = store.ActiveTarget();

        Assert.NotNull(target);
        Assert.Equal(id, target.Profile.Id.Value);
        Assert.Equal("judge-1", target.Model);
        Assert.Equal(7, target.TimeoutSeconds);
    }

    [Fact]
    public void RemovedProvider_ReadsAsNotConfigured_AndSavesStillWork()
    {
        var providers = NewProviders();
        var id = AddApiProvider(providers);
        var store = NewStore(providers);
        store.Update(enabled: true, providerId: id, model: "judge-1");

        providers.Delete(LlmProviderId.Parse(id));

        var view = store.GetView();
        Assert.False(view.IsConfigured);
        Assert.Contains("removed", view.Problem);
        Assert.Null(store.ActiveTarget());
        // A save of the judge settings still works, so the user can pick another provider.
        Assert.Equal(9, store.Update(timeoutSeconds: 9).TimeoutSeconds);
    }

    [Fact]
    public void DisabledProvider_ReadsAsNotConfigured()
    {
        var providers = NewProviders();
        var id = AddApiProvider(providers);
        var store = NewStore(providers);
        store.Update(enabled: true, providerId: id, model: "judge-1");

        providers.Update(LlmProviderId.Parse(id), new UpdateProviderProfileRequest(Enabled: false));

        Assert.False(store.GetView().IsConfigured);
        Assert.Null(store.ActiveTarget());
    }

    [Fact]
    public void ResolveUnsaved_UsesTheValuesGivenWithoutSaving()
    {
        var providers = NewProviders();
        var id = AddApiProvider(providers);
        var store = NewStore(providers);

        var target = store.ResolveUnsaved(id, "probe-model", out var problem);

        Assert.Null(problem);
        Assert.NotNull(target);
        Assert.Equal("probe-model", target.Model);
        Assert.False(store.GetView().Enabled);
        Assert.Null(store.GetView().ProviderId);
    }

    [Fact]
    public void Config_SurvivesANewStoreInstance()
    {
        var providers = NewProviders();
        var id = AddApiProvider(providers);
        NewStore(providers).Update(enabled: true, providerId: id, model: "judge-1");

        Assert.True(NewStore(providers).GetView().IsConfigured);
    }

    [Fact]
    public void CorruptConfigFile_DegradesToOffInsteadOfThrowing()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        File.WriteAllText(ConfigPath, "{ not json");

        var store = NewStore();

        Assert.False(store.GetView().IsConfigured);
        Assert.Null(store.ActiveTarget());
    }

    [Fact]
    public void LegacyFile_MovesIntoAnApiProviderOnce_AndDropsTheKeyFromTheFile()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new
        {
            enabled = true,
            baseUrl = BaseUrl,
            model = "judge-1",
            apiKey = Key,
            timeoutSeconds = 12,
        }));

        var providers = NewProviders();
        var view = NewStore(providers).GetView();

        Assert.True(view.IsConfigured);
        Assert.Equal("api", view.ProviderKind);
        Assert.Equal("judge-1", view.Model);
        Assert.Equal(12, view.TimeoutSeconds);
        Assert.Equal(BaseUrl, providers.GetList().FindLegacy()!.BaseUrl);

        var raw = File.ReadAllText(ConfigPath);
        Assert.DoesNotContain(Key, raw);
        Assert.DoesNotContain("baseUrl", raw);

        // A second start finds the same provider instead of adding another one.
        _ = NewStore(providers);
        Assert.Single(providers.GetList().Profiles);
    }

    [Fact]
    public void LegacyFile_WithAnInvalidEndpoint_KeepsItsValuesForAnotherTry()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new
        {
            enabled = true,
            baseUrl = "not-a-web-address",
            model = "judge-1",
            apiKey = Key,
        }));

        var view = NewStore().GetView();

        Assert.False(view.IsConfigured);
        // Nothing is lost: the values stay in the file until they can be moved.
        var raw = File.ReadAllText(ConfigPath);
        Assert.Contains("not-a-web-address", raw);
        Assert.Contains(Key, raw);
    }

    [Fact]
    public void FirstRun_WritesATemplateSoTheKeysAreDiscoverable()
    {
        _ = NewStore();

        Assert.True(File.Exists(ConfigPath));
        var raw = File.ReadAllText(ConfigPath);
        Assert.Contains("\"enabled\"", raw);
        Assert.Contains("\"providerId\"", raw);
        Assert.Contains("\"model\"", raw);
    }

    [Fact]
    public void DeletedConfig_IsRecreatedOnTheNextRun()
    {
        _ = NewStore();
        File.Delete(ConfigPath);

        _ = NewStore();

        Assert.True(File.Exists(ConfigPath));
    }

    [Fact]
    public void CorruptConfig_IsNotOverwrittenSoItCanBeInspected()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        File.WriteAllText(ConfigPath, "{ not json");

        _ = NewStore();

        Assert.Equal("{ not json", File.ReadAllText(ConfigPath));
    }
}
