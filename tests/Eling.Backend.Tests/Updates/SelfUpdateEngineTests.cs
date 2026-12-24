using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Eling.Backend.Updates;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Updates;

/// <summary>
/// The self-update engine against a scratch install directory and a fake GitHub:
/// the version gate must skip the download, a bad digest must change nothing,
/// and a successful swap must replace the UI first, rename the binary aside and
/// record the on-disk version in the marker.
/// </summary>
public sealed class SelfUpdateEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-selfupdate-{Guid.NewGuid():N}");

    private readonly string _install;
    private readonly LastUpdateStore _marker;

    public SelfUpdateEngineTests()
    {
        _install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(_install, SelfUpdateEngine.DashboardUiDirectoryName));
        File.WriteAllText(
            Path.Combine(_install, SelfUpdateEngine.DashboardUiDirectoryName, SelfUpdateEngine.DashboardIndexFileName),
            "<html>old</html>");
        File.WriteAllText(Path.Combine(_install, SelfUpdateEngine.BinaryFileName), "old-binary");
        _marker = new LastUpdateStore(new UserScope(_root), NullLogger<LastUpdateStore>.Instance);
    }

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
    public void AssetNameFor_MapsSupportedPlatforms_AndRejectsOthers()
    {
        Assert.Equal(
            "eling-backend-win-x64.zip",
            SelfUpdateEngine.AssetNameFor(isWindows: true, isLinux: false, isMacOs: false, Architecture.X64));
        Assert.Equal(
            "eling-backend-linux-arm64.tar.gz",
            SelfUpdateEngine.AssetNameFor(isWindows: false, isLinux: true, isMacOs: false, Architecture.Arm64));
        Assert.Equal(
            "eling-backend-osx-x64.tar.gz",
            SelfUpdateEngine.AssetNameFor(isWindows: false, isLinux: false, isMacOs: true, Architecture.X64));

        Assert.Null(SelfUpdateEngine.AssetNameFor(false, false, false, Architecture.X64));
        Assert.Null(SelfUpdateEngine.AssetNameFor(true, false, false, Architecture.X86));
    }

    [Fact]
    public async Task Apply_NotNewer_SkipsDownloadAndReportsUpToDate()
    {
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson("v0.1.0-pre.30", [1, 2, 3]),
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.UpToDate, result.Status);
        Assert.Equal(0, handler.AssetCalls);
    }

    [Fact]
    public async Task Apply_Newer_InstallsUiAndBinary_AndRecordsMarker()
    {
        var payload = BuildArchive("new-binary", "<html>new</html>");
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson("v0.1.0-pre.32", payload),
            AssetBytes = payload,
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.Applied, result.Status);
        Assert.True(result.RestartRequired);
        Assert.Equal("new-binary", File.ReadAllText(Path.Combine(_install, SelfUpdateEngine.BinaryFileName)));
        Assert.Equal(
            "<html>new</html>",
            File.ReadAllText(Path.Combine(
                _install,
                SelfUpdateEngine.DashboardUiDirectoryName,
                SelfUpdateEngine.DashboardIndexFileName)));
        Assert.True(File.Exists(
            Path.Combine(_install, SelfUpdateEngine.BinaryFileName + SelfUpdateEngine.OldFileMarker + Environment.ProcessId)));

        var marker = _marker.Read();
        Assert.NotNull(marker);
        Assert.Equal("0.1.0-pre.32", marker.InstalledVersion);
        Assert.Equal(SelfUpdateStatus.Applied, marker.Status);
    }

    [Fact]
    public async Task Apply_DigestMismatch_FailsAndLeavesInstallUntouched()
    {
        var payload = BuildArchive("new-binary", "<html>new</html>");
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson(
                "v0.1.0-pre.32",
                payload,
                digestOverride: "sha256:" + new string('0', 64)),
            AssetBytes = payload,
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.Failed, result.Status);
        Assert.Equal("old-binary", File.ReadAllText(Path.Combine(_install, SelfUpdateEngine.BinaryFileName)));
        Assert.Null(_marker.Read());
        Assert.False(File.Exists(Path.Combine(_install, SelfUpdateEngine.BinaryFileName + SelfUpdateEngine.PendingSuffix)));
    }

    [Fact]
    public async Task Apply_PayloadWithoutDashboardUi_Fails()
    {
        var payload = BuildArchive("new-binary", "<html>new</html>", includeUi: false);
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson("v0.1.0-pre.32", payload),
            AssetBytes = payload,
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.Failed, result.Status);
        Assert.Contains("incomplete", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("old-binary", File.ReadAllText(Path.Combine(_install, SelfUpdateEngine.BinaryFileName)));
    }

    [Fact]
    public async Task Apply_DryRun_ReportsPlanWithoutDownloadOrWrite()
    {
        var payload = BuildArchive("new-binary", "<html>new</html>");
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson("v0.1.0-pre.32", payload),
            AssetBytes = payload,
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: true);

        Assert.Equal(SelfUpdateStatus.Planned, result.Status);
        Assert.True(result.UpdateAvailable);
        Assert.Equal(0, handler.AssetCalls);
        Assert.Equal("old-binary", File.ReadAllText(Path.Combine(_install, SelfUpdateEngine.BinaryFileName)));
        Assert.Null(_marker.Read());
    }

    [Fact]
    public async Task Apply_SourceCheckout_IsUnsupported()
    {
        var handler = new FakeHandler { ReleasesJson = ReleasesJson("v0.1.0-pre.32", [1]) };
        var client = new GitHubReleaseClient(new HttpClient(handler), NullLogger<GitHubReleaseClient>.Instance);
        var engine = new SelfUpdateEngine(
            client,
            _marker,
            NullLogger<SelfUpdateEngine>.Instance,
            installDirectory: Path.Combine(_root, "checkout"),
            currentVersion: "0.1.0-pre.30");

        var result = await engine.ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.Unsupported, result.Status);
        Assert.Equal(0, handler.AssetCalls);
    }

    [Fact]
    public async Task Apply_ReleaseWithoutPlatformAsset_IsUnsupported()
    {
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson("v0.1.0-pre.32", [1], assetName: "eling-backend-unknown.zip"),
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.Unsupported, result.Status);
        Assert.Equal(0, handler.AssetCalls);
    }

    [Fact]
    public void ApplyPendingUpdate_SwapsParkedBinaryAtStartup()
    {
        var binary = Path.Combine(_install, SelfUpdateEngine.BinaryFileName);
        var pending = binary + SelfUpdateEngine.PendingSuffix;
        File.WriteAllText(pending, "pending-binary");

        NewEngine(new FakeHandler()).ApplyPendingUpdate();

        Assert.Equal("pending-binary", File.ReadAllText(binary));
        Assert.False(File.Exists(pending));
    }

    [Fact]
    public void Cleanup_RemovesOldFilesAndStaging_ButKeepsPending()
    {
        var oldFile = Path.Combine(_install, SelfUpdateEngine.BinaryFileName + SelfUpdateEngine.OldFileMarker + "999");
        var oldUi = Path.Combine(_install, SelfUpdateEngine.DashboardUiDirectoryName + SelfUpdateEngine.OldFileMarker + "999");
        var staging = Path.Combine(_install, SelfUpdateEngine.UpdateDirectoryName, "staging-v1");
        var pending = Path.Combine(_install, SelfUpdateEngine.BinaryFileName + SelfUpdateEngine.PendingSuffix);
        File.WriteAllText(oldFile, "old");
        Directory.CreateDirectory(oldUi);
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "payload"), "payload");
        File.WriteAllText(pending, "pending");

        NewEngine(new FakeHandler()).Cleanup();

        Assert.False(File.Exists(oldFile));
        Assert.False(Directory.Exists(oldUi));
        Assert.False(Directory.Exists(staging));
        Assert.True(File.Exists(pending));
    }

    [Fact]
    public void Describe_AfterSwap_ReportsRestartRequiredAndNoAvailableUpdate()
    {
        _marker.Write(new LastUpdateRecord
        {
            FromVersion = "0.1.0-pre.30",
            ToVersion = "v0.1.0-pre.32",
            InstalledVersion = "0.1.0-pre.32",
            AppliedAt = DateTimeOffset.UtcNow,
            Status = SelfUpdateStatus.Applied,
        });
        var status = new UpdateStatus
        {
            CurrentVersion = "0.1.0-pre.30",
            LatestVersion = "v0.1.0-pre.32",
            UpdateAvailable = true,
        };

        var described = NewEngine(new FakeHandler()).Describe(status);

        Assert.True(described.RestartRequired);
        Assert.False(described.UpdateAvailable);
        Assert.Equal("0.1.0-pre.32", described.InstalledVersion);
    }

    [Fact]
    public async Task Apply_SwapRefused_ParksPendingBinaryAndReportsStaged()
    {
        // A directory where the binary should be makes the final move fail,
        // which is the "rename refused" path: the update must stage, not lie.
        var binary = Path.Combine(_install, SelfUpdateEngine.BinaryFileName);
        File.Delete(binary);
        Directory.CreateDirectory(binary);

        var payload = BuildArchive("new-binary", "<html>new</html>");
        var handler = new FakeHandler
        {
            ReleasesJson = ReleasesJson("v0.1.0-pre.32", payload),
            AssetBytes = payload,
        };

        var result = await NewEngine(handler).ApplyAsync(dryRun: false);

        Assert.Equal(SelfUpdateStatus.Staged, result.Status);
        Assert.True(File.Exists(binary + SelfUpdateEngine.PendingSuffix));
        Assert.Equal(SelfUpdateStatus.Staged, _marker.Read()?.Status);
    }

    private SelfUpdateEngine NewEngine(FakeHandler handler, string currentVersion = "0.1.0-pre.30")
    {
        var client = new GitHubReleaseClient(new HttpClient(handler), NullLogger<GitHubReleaseClient>.Instance);
        return new SelfUpdateEngine(
            client,
            _marker,
            NullLogger<SelfUpdateEngine>.Instance,
            installDirectory: _install,
            currentVersion: currentVersion);
    }

    private static string ReleasesJson(
        string tag,
        byte[] asset,
        string? digestOverride = null,
        string? assetName = null)
    {
        var name = assetName ?? SelfUpdateEngine.AssetNameForThisPlatform()
            ?? "eling-backend-win-x64.zip";
        var digest = digestOverride
            ?? "sha256:" + Convert.ToHexString(SHA256.HashData(asset)).ToLowerInvariant();

        return $$"""
            [
              {
                "tag_name": "{{tag}}",
                "draft": false,
                "html_url": "https://example.test/{{tag}}",
                "body": "notes",
                "assets": [
                  {
                    "name": "{{name}}",
                    "browser_download_url": "https://example.test/download",
                    "digest": "{{digest}}",
                    "size": {{asset.Length}}
                  }
                ]
              }
            ]
            """;
    }

    /// <summary>A release archive in the format this platform downloads.</summary>
    private static byte[] BuildArchive(
        string binaryContent,
        string uiContent,
        bool includeUi = true)
    {
        var files = new List<(string Name, string Content)> { (SelfUpdateEngine.BinaryFileName, binaryContent) };
        if (includeUi)
        {
            files.Add((
                $"{SelfUpdateEngine.DashboardUiDirectoryName}/{SelfUpdateEngine.DashboardIndexFileName}",
                uiContent));
        }

        return OperatingSystem.IsWindows() ? BuildZip(files) : BuildTarGz(files);
    }

    private static byte[] BuildZip(IEnumerable<(string Name, string Content)> files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return stream.ToArray();
    }

    private static byte[] BuildTarGz(IEnumerable<(string Name, string Content)> files)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionMode.Compress, leaveOpen: true))
        using (var writer = new TarWriter(gzip))
        {
            foreach (var (name, content) in files)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
                });
            }
        }

        return stream.ToArray();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public string ReleasesJson { get; set; } = "[]";

        public byte[] AssetBytes { get; set; } = [];

        public int AssetCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsoluteUri.Contains("api.github.com", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ReleasesJson),
                });
            }

            AssetCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(AssetBytes),
            });
        }
    }
}
