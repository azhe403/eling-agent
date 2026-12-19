using Eling.Core.Backup;

namespace Eling.Core.Tests;

public class BackupRemoteUrlTests
{
    [Fact]
    public void HttpsUrl_IsAccepted()
    {
        Assert.True(BackupRemoteUrl.TryNormalize(
            "https://github.com/azhe403/eling-data-backup.git",
            out var normalized,
            out var error));

        Assert.Null(error);
        Assert.Equal("https://github.com/azhe403/eling-data-backup.git", normalized);
    }

    [Fact]
    public void HttpUrl_IsRejected()
    {
        Assert.False(BackupRemoteUrl.TryNormalize("http://example.test/repo.git", out _, out var error));
        Assert.Contains("https", error);
    }

    [Fact]
    public void UrlWithEmbeddedCredentials_IsRejected()
    {
        Assert.False(BackupRemoteUrl.TryNormalize(
            "https://user:token@github.com/azhe403/eling-data-backup.git",
            out _,
            out var error));

        Assert.Contains("token field", error);
    }

    [Fact]
    public void LocalPath_IsAccepted()
    {
        var path = Path.Combine(Path.GetTempPath(), "eling-backup-remote.git");

        Assert.True(BackupRemoteUrl.TryNormalize(path, out var normalized, out var error));

        Assert.Null(error);
        Assert.Equal(Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar), normalized);
    }

    [Fact]
    public void Blank_IsRejected()
    {
        Assert.False(BackupRemoteUrl.TryNormalize("  ", out _, out var error));
        Assert.NotNull(error);
    }
}
