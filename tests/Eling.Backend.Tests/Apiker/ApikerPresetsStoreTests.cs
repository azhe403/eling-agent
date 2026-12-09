using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Xunit;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerPresetsStoreTests : IDisposable
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-12-09T00:00:00Z");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-apikerpresets-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ChangeToken_MovesWhenAPresetIsWrittenAndDeleted()
    {
        Directory.CreateDirectory(_root);
        var empty = ApikerPresetsStore.ChangeToken(_root);

        var added = Assert.Single(ApikerPresetsStore.Add(_root, "r1", "prod", "{}", Stamp));
        var afterAdd = ApikerPresetsStore.ChangeToken(_root);
        Assert.NotEqual(empty, afterAdd);

        ApikerPresetsStore.Delete(_root, added.Id);
        Assert.NotEqual(afterAdd, ApikerPresetsStore.ChangeToken(_root));
    }

    [Fact]
    public void ChangeToken_IsStableWithoutWrites()
    {
        Directory.CreateDirectory(_root);
        ApikerPresetsStore.Add(_root, "r1", "prod", "{}", Stamp);

        Assert.Equal(ApikerPresetsStore.ChangeToken(_root), ApikerPresetsStore.ChangeToken(_root));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
