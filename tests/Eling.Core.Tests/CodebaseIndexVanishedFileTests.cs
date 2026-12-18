using Eling.Core.Codebase;

namespace Eling.Core.Tests;

/// <summary>
/// A file can be deleted between the directory enumeration and the read that
/// follows it - build output, a temp file, an editor swap. That is routine,
/// so the indexer skips it instead of failing the whole batch with an ERROR.
/// </summary>
public sealed class CodebaseIndexVanishedFileTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-codebase-vanished-" + Guid.NewGuid().ToString("N"));

    public CodebaseIndexVanishedFileTests() => Directory.CreateDirectory(_root);

    private string File(string name) => Path.Combine(_root, name);

    [Fact]
    public void ExistingFile_ReturnsNullForADeletedFile()
    {
        var path = File("gone.cs");
        System.IO.File.WriteAllText(path, "class Gone { }");
        System.IO.File.Delete(path);

        Assert.Null(CodebaseIndexService.ExistingFile(path));
    }

    [Fact]
    public void ExistingFile_ReturnsMetadataForALiveFile()
    {
        var path = File("live.cs");
        System.IO.File.WriteAllText(path, "class Live { }");

        var info = CodebaseIndexService.ExistingFile(path);

        Assert.NotNull(info);
        Assert.True(info!.Length > 0);
    }

    [Fact]
    public async Task ReadExistingAsync_ReturnsNullForADeletedFile()
    {
        var path = File("gone.cs");
        await System.IO.File.WriteAllTextAsync(path, "class Gone { }");
        System.IO.File.Delete(path);

        Assert.Null(await CodebaseIndexService.ReadExistingAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task ReadExistingAsync_ReturnsContentForALiveFile()
    {
        var path = File("live.cs");
        await System.IO.File.WriteAllTextAsync(path, "class Live { }");

        Assert.Equal("class Live { }", await CodebaseIndexService.ReadExistingAsync(path, CancellationToken.None));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) { TestLogs.Log("test cleanup: delete temp dir failed", ex); }
    }
}
