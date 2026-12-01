using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

/// <summary>The Apiker files are meant to be read and diffed by people.</summary>
public sealed class ApikerPersistenceFormatTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-apikerformat-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void WorkspaceIndex_IsWrittenIndented()
    {
        var userScope = new UserScope(_root);
        var store = new JsonApikerStore(userScope, NullLogger<JsonApikerStore>.Instance);
        var stamp = DateTimeOffset.Parse("2026-12-01T00:00:00Z");

        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Readable", null, null, 0, stamp, stamp)],
        });

        AssertIndented(Path.Combine(userScope.ConfigDirectory, "apiker", "apiker.json"));
    }

    [Fact]
    public void Config_IsWrittenIndented()
    {
        var userScope = new UserScope(_root);
        var store = new ApikerConfigStore(userScope, NullLogger<ApikerConfigStore>.Instance);

        store.Update(current => current with { MaxRedirects = 3 });

        AssertIndented(Path.Combine(userScope.ConfigDirectory, "apiker", "config.json"));
    }

    private static void AssertIndented(string path)
    {
        var lines = File.ReadAllLines(path);
        Assert.True(lines.Length > 1, $"{Path.GetFileName(path)} is written on a single line");
        Assert.StartsWith("  \"", lines[1]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
