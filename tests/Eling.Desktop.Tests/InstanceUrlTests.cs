using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

public sealed class InstanceUrlTests
{
    [Theory]
    [InlineData("192.168.1.10:4417", "http://192.168.1.10:4417")]
    [InlineData("http://192.168.1.10:4417/", "http://192.168.1.10:4417")]
    [InlineData("https://eling.example.com/api/", "https://eling.example.com/api")]
    [InlineData("http://[::1]:4417", "http://[::1]:4417")]
    public void TryNormalize_AcceptsAndNormalizes(string input, string expected)
    {
        // Act
        var accepted = InstanceUrl.TryNormalize(input, out var normalized, out var error);

        // Assert
        Assert.True(accepted, error);
        Assert.Null(error);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://host")]
    [InlineData("http://")]
    [InlineData("not a url")]
    public void TryNormalize_RejectsWithMessage(string input)
    {
        // Act
        var accepted = InstanceUrl.TryNormalize(input, out var normalized, out var error);

        // Assert
        Assert.False(accepted);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void TryNormalize_EmptyAddress_RequiresAddress()
    {
        // Act
        var accepted = InstanceUrl.TryNormalize("   ", out _, out var error);

        // Assert
        Assert.False(accepted);
        Assert.Equal("Address is required.", error);
    }

    [Fact]
    public void TryNormalize_TrimsSurroundingWhitespace()
    {
        // Act
        var accepted = InstanceUrl.TryNormalize("  http://192.168.1.10:4417/  ", out var normalized, out _);

        // Assert
        Assert.True(accepted);
        Assert.Equal("http://192.168.1.10:4417", normalized);
    }

    [Fact]
    public void SuggestName_UsesHost()
    {
        // Act
        var name = InstanceUrl.SuggestName("http://192.168.1.10:4417");

        // Assert
        Assert.Equal("192.168.1.10", name);
    }
}
