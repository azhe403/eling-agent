using System.Net;
using System.Net.Http;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The optional Access token of a remote instance: add and edit rules, secret placement, and the refusal status.</summary>
[Collection(UserScopeCollection.Name)]
public sealed class InstanceAccessFormTests : IDisposable
{
    private const string ClientId = "test-client-id.access";
    private const string ClientSecret = "test-secret-value";
    private const string HttpsAddress = "https://eling.example.test";

    private readonly string _scopeDir = Path.Combine(AppContext.BaseDirectory, $"instance-access-{Guid.NewGuid():N}");
    private readonly string _credentialDir = Path.Combine(AppContext.BaseDirectory, $"instance-access-creds-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");
    private readonly AccessCredentialStore _credentials;
    private readonly InstancesViewModel _instances;

    public InstanceAccessFormTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
        _credentials = new AccessCredentialStore(_credentialDir);
        _instances = new InstancesViewModel(
            new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance),
            new NoopLocalBackend(),
            NullLogger<InstancesViewModel>.Instance,
            uiDispatcher: action =>
            {
                action();
                return true;
            },
            httpClients: new InstanceHttpClientFactory(_credentials),
            credentials: _credentials);
    }

    public void Dispose()
    {
        _instances.Dispose();
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        foreach (var directory in new[] { _scopeDir, _credentialDir })
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class NoopLocalBackend : ILocalBackend
    {
        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string> EnsureRunningAsync(CancellationToken ct) => Task.FromResult("http://127.0.0.1:4417");
    }

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private InstanceRowViewModel AddRemoteWithToken()
    {
        Assert.Null(_instances.TryAdd("Office", HttpsAddress, ClientId, ClientSecret));
        return Assert.Single(_instances.Items, item => !item.Model.IsLocal);
    }

    [Fact]
    public void TokenOnPlainHttpAddress_IsRefused()
    {
        var error = _instances.TryAdd("Office", "http://192.168.1.10:4417", ClientId, ClientSecret);

        Assert.Equal("A service token needs an https address.", error);
    }

    [Fact]
    public void OnlyOnePartOfTheToken_IsRefused()
    {
        var error = _instances.TryAdd("Office", HttpsAddress, ClientId, null);

        Assert.Equal("Enter both the Client ID and the Client Secret, or neither.", error);
    }

    [Fact]
    public void ValidToken_StoresSecretApart_AndNotInSettingsFile()
    {
        var row = AddRemoteWithToken();

        Assert.True(row.HasAccessToken);
        Assert.Equal(new AccessToken(ClientId, ClientSecret), _credentials.GetToken(row.Model.Id));

        var settingsFile = Assert.Single(Directory.EnumerateFiles(_scopeDir, "desktop-settings.json", SearchOption.AllDirectories));
        var settingsText = File.ReadAllText(settingsFile);
        Assert.DoesNotContain(ClientSecret, settingsText);
    }

    [Fact]
    public void EditOpensWithTheClientIdButNeverTheSecret()
    {
        var row = AddRemoteWithToken();

        _instances.StartTokenEdit(row);

        Assert.True(row.IsEditingToken);
        Assert.Equal(ClientId, row.TokenClientIdText);
        Assert.Equal("", row.TokenSecretText);
    }

    [Fact]
    public void EditWithBlankSecret_KeepsTheStoredSecret()
    {
        var row = AddRemoteWithToken();
        _instances.StartTokenEdit(row);
        row.TokenClientIdText = "rotated-client-id.access";

        Assert.Null(_instances.SaveAccessToken(row));

        Assert.Equal(new AccessToken("rotated-client-id.access", ClientSecret), _credentials.GetToken(row.Model.Id));
        Assert.False(row.IsEditingToken);
    }

    [Fact]
    public void EditWithNewSecret_ReplacesTheStoredSecret()
    {
        var row = AddRemoteWithToken();
        _instances.StartTokenEdit(row);
        row.TokenSecretText = "replacement-secret-value";

        Assert.Null(_instances.SaveAccessToken(row));

        Assert.Equal(new AccessToken(ClientId, "replacement-secret-value"), _credentials.GetToken(row.Model.Id));
    }

    [Fact]
    public void EditWithoutAStoredSecret_NeedsTheSecret()
    {
        Assert.Null(_instances.TryAdd("Office", HttpsAddress));
        var row = Assert.Single(_instances.Items, item => !item.Model.IsLocal);
        _instances.StartTokenEdit(row);
        row.TokenClientIdText = ClientId;

        Assert.Equal("Enter the Client Secret.", _instances.SaveAccessToken(row));
        Assert.False(row.HasAccessToken);
    }

    [Fact]
    public void RemoveToken_KeepsTheInstance()
    {
        var row = AddRemoteWithToken();

        _instances.RemoveAccessToken(row);

        Assert.False(row.HasAccessToken);
        Assert.Null(_credentials.GetToken(row.Model.Id));
        Assert.Contains(row, _instances.Items);
    }

    [Fact]
    public async Task AccessRefusal_ReportsAccessRefusedStatus()
    {
        var instance = new ElingInstance("remote", "Office", HttpsAddress);
        _credentials.SaveToken("remote", new AccessToken(ClientId, ClientSecret));
        var inner = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var connection = new InstanceConnection(
            instance,
            new NoopLocalBackend(),
            () => new HttpClient(new AccessServiceTokenHandler(new Uri(HttpsAddress), () => _credentials.GetToken("remote")) { InnerHandler = inner }));

        var status = await connection.ProbeAsync();

        Assert.Equal(InstanceStatus.AccessRefused, status);
    }

    [Fact]
    public async Task AccessProtectedWithoutToken_ReportsAccessRequiredStatus()
    {
        var instance = new ElingInstance("unsaved", "Office", HttpsAddress);
        var marked = new HttpResponseMessage(HttpStatusCode.Forbidden);
        marked.Headers.Add("cf-access-aud", "test-audience");
        var inner = new CapturingHandler(_ => marked);
        using var connection = new InstanceConnection(
            instance,
            new NoopLocalBackend(),
            () => new HttpClient(new AccessServiceTokenHandler(new Uri(HttpsAddress), () => _credentials.GetToken("unsaved")) { InnerHandler = inner }));

        var status = await connection.ProbeAsync();

        Assert.Equal(InstanceStatus.AccessRequired, status);
    }

    [Fact]
    public void SaveWithBlankSecretAndNothingStored_ShowsErrorInsideEditor()
    {
        Assert.Null(_instances.TryAdd("Office", HttpsAddress));
        var row = Assert.Single(_instances.Items, item => !item.Model.IsLocal);
        _instances.StartTokenEdit(row);
        row.TokenClientIdText = ClientId;

        var error = _instances.SaveAccessToken(row);

        Assert.Equal("Enter the Client Secret.", error);
        Assert.True(row.TokenMessage.IsError);
        Assert.Equal("Enter the Client Secret.", row.TokenMessage.Text);
        Assert.True(row.IsEditingToken);
        Assert.False(row.HasAccessToken);
    }

    [Fact]
    public void OpeningTheTokenEditor_HidesTheRowTest_UntilItCloses()
    {
        var row = AddRemoteWithToken();
        Assert.True(row.ShowInstanceTest);

        _instances.StartTokenEdit(row);
        Assert.False(row.ShowInstanceTest);

        _instances.CancelTokenEdit(row);
        Assert.True(row.ShowInstanceTest);
    }

    [Fact]
    public void EditingAField_ClearsTheOldVerdict()
    {
        var row = AddRemoteWithToken();
        _instances.StartTokenEdit(row);
        row.TokenMessage.Error("Offline. Check that Eling runs there and the address is right.");

        row.TokenSecretText = "typed-again";

        Assert.False(row.TokenMessage.HasText);
    }

    [Fact]
    public async Task TestToken_WithoutClientId_ShowsErrorInsideEditor_AndWritesNothing()
    {
        var row = AddRemoteWithToken();
        _instances.StartTokenEdit(row);
        row.TokenClientIdText = "";

        await _instances.TestTokenAsync(row);

        Assert.Equal("Enter the Client ID first.", row.TokenMessage.Text);
        Assert.True(row.TokenMessage.IsError);
        Assert.Equal(new AccessToken(ClientId, ClientSecret), _credentials.GetToken(row.Model.Id));
    }

    [Fact]
    public async Task ProbeCandidate_RejectsBadInput_WithoutTouchingTheNetwork()
    {
        var empty = await _instances.ProbeCandidateAsync("", "", "");
        var halfToken = await _instances.ProbeCandidateAsync(HttpsAddress, ClientId, "");
        var plainHttpToken = await _instances.ProbeCandidateAsync("http://192.168.1.10:4417", ClientId, ClientSecret);

        Assert.False(empty.IsOnline);
        Assert.Equal("Address is required.", empty.Message);
        Assert.Equal("Enter both the Client ID and the Client Secret, or neither.", halfToken.Message);
        Assert.Equal("A service token needs an https address.", plainHttpToken.Message);
    }

    [Fact]
    public void AddForm_ChangingAField_ClearsItsTestVerdict()
    {
        _instances.AddTestMessage.Error("Offline. Check that Eling runs there and the address is right.");

        _instances.NewInstanceAddress = HttpsAddress;

        Assert.False(_instances.AddTestMessage.HasText);
    }
}
