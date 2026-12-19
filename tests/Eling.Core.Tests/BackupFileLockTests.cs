using Eling.Core.Backup;

namespace Eling.Core.Tests;

public class BackupFileLockTests
{
    [Fact]
    public async Task SecondHolderTimesOut_AndReleaseLetsItIn()
    {
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, "mirror.lock");

        var first = await BackupFileLock.AcquireAsync(path, TimeSpan.FromSeconds(2));
        Assert.NotNull(first);

        var second = await BackupFileLock.AcquireAsync(path, TimeSpan.FromMilliseconds(300));
        Assert.Null(second);

        await first!.DisposeAsync();

        await using var third = await BackupFileLock.AcquireAsync(path, TimeSpan.FromSeconds(2));
        Assert.NotNull(third);
    }
}
