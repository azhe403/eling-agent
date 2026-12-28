using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>The Access token file: per-instance entries, reloaded from disk, and owner-only on Unix.</summary>
public sealed class AccessCredentialStoreTests : IDisposable
{
    private const string ClientId = "test-client-id.access";
    private const string ClientSecret = "test-secret-value";
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, $"access-credentials-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void SavedToken_IsReadBackAfterReload()
    {
        new AccessCredentialStore(_directory).SaveToken("remote-1", new AccessToken(ClientId, ClientSecret));

        Assert.Equal(new AccessToken(ClientId, ClientSecret), new AccessCredentialStore(_directory).GetToken("remote-1"));
    }

    [Fact]
    public void Remove_DropsOnlyThatInstance()
    {
        var store = new AccessCredentialStore(_directory);
        store.SaveToken("remote-1", new AccessToken(ClientId, ClientSecret));
        store.SaveToken("remote-2", new AccessToken("other-client-id.access", "other-secret-value"));

        store.RemoveToken("remote-1");

        var reloaded = new AccessCredentialStore(_directory);
        Assert.Null(reloaded.GetToken("remote-1"));
        Assert.Equal("other-client-id.access", reloaded.GetToken("remote-2")?.ClientId);
    }

    [Fact]
    public void UnknownInstance_HasNoToken()
    {
        Assert.Null(new AccessCredentialStore(_directory).GetToken("missing"));
    }

    [Fact]
    public void TokenFile_IsOwnerOnlyOnUnix()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        new AccessCredentialStore(_directory).SaveToken("remote-1", new AccessToken(ClientId, ClientSecret));

        var mode = File.GetUnixFileMode(Path.Combine(_directory, "access-credentials.json"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }
}
