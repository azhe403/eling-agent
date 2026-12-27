using System.Text;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The entry that lets the dock of a Linux desktop recognize the window.</summary>
public sealed class LinuxDesktopEntryTests : IDisposable
{
    private readonly string _dataDirectory = Directory.CreateTempSubdirectory("eling-entry-").FullName;

    private string EntryPath => Path.Combine(_dataDirectory, "applications", "eling-desktop.desktop");

    public void Dispose() => Directory.Delete(_dataDirectory, recursive: true);

    private string Register(string program, string? dotnetRoot = null)
    {
        new LinuxDesktopEntry(_dataDirectory, NullLogger.Instance).Register(
            [program],
            name => name == "DOTNET_ROOT" ? dotnetRoot : null,
            () => new MemoryStream(Encoding.UTF8.GetBytes("icon")));
        return File.ReadAllText(EntryPath);
    }

    [Fact]
    public void TheEntry_NamesTheWindowClass_AndItsIconExists()
    {
        var lines = Register("/opt/eling/eling-desktop").Split('\n');

        Assert.Contains("StartupWMClass=eling-desktop", lines);
        Assert.Contains("Exec=\"/opt/eling/eling-desktop\"", lines);
        Assert.True(File.Exists(lines.Single(line => line.StartsWith("Icon=", StringComparison.Ordinal))["Icon=".Length..]));
    }

    [Fact]
    public void AnotherProgram_ReplacesTheEntry()
    {
        Register("/old/eling-desktop");

        Assert.Contains("Exec=\"env\" \"DOTNET_ROOT=/dotnet\" \"/new/eling-desktop\"", Register("/new/eling-desktop", "/dotnet"));
    }

    [Fact]
    public void AnEntryOfTheUser_Stays()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(EntryPath)!);
        File.WriteAllText(EntryPath, "[Desktop Entry]\nName=Mine\n");

        Assert.Equal("[Desktop Entry]\nName=Mine\n", Register("/opt/eling-desktop"));
    }

    [Fact]
    public void SpecialCharacters_StayPartOfThePath() =>
        Assert.Contains("Exec=\"/a b/100%%/\\\\$x\"", Register("/a b/100%/$x"));
}
