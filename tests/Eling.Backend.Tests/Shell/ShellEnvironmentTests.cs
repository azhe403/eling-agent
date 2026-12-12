using Eling.Backend.Shell;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// Names and values reach the operating system verbatim, so the only checks
/// that matter are the portable name shape, embedded NULs and the size caps.
/// Error text may name the variable but must never repeat its value.
/// </summary>
public sealed class ShellEnvironmentTests
{
    private const string SecretValue = "s3cr3t-value-xyz";

    [Fact]
    public void NoEnvironment_IsAccepted()
    {
        Assert.True(ShellEnvironment.Validate(null).Ok);
        Assert.True(ShellEnvironment.Validate(new Dictionary<string, string>()).Ok);
    }

    [Fact]
    public void ValidMap_IsKeptAndReadBackCaseInsensitively()
    {
        var result = ShellEnvironment.Validate(new Dictionary<string, string>
        {
            ["ELING_TEST_A"] = "one",
            ["eling_test_b"] = "two"
        });

        Assert.True(result.Ok);
        Assert.Equal("one", result.Variables["eling_test_a"]);
        Assert.Equal("two", result.Variables["ELING_TEST_B"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1BAD")]
    [InlineData("WITH-DASH")]
    [InlineData("WITH SPACE")]
    [InlineData("WITH=EQUALS")]
    public void InvalidName_IsRefused(string name)
    {
        var result = ShellEnvironment.Validate(new Dictionary<string, string> { [name] = SecretValue });

        Assert.False(result.Ok);
        Assert.NotEmpty(result.Error);
        Assert.DoesNotContain(SecretValue, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValueWithAnEmbeddedNul_IsRefused()
    {
        var result = ShellEnvironment.Validate(new Dictionary<string, string> { ["ELING_TEST"] = "a\0b" });

        Assert.False(result.Ok);
        Assert.Contains("ELING_TEST", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TooManyEntries_IsRefused()
    {
        var environment = Enumerable.Range(0, ShellEnvironment.MaxEntries + 1)
            .ToDictionary(i => $"ELING_TEST_{i}", i => "v");

        Assert.False(ShellEnvironment.Validate(environment).Ok);
    }

    [Fact]
    public void OversizedValue_IsRefused()
    {
        var environment = new Dictionary<string, string>
        {
            ["ELING_TEST"] = new string('x', ShellEnvironment.MaxValueLength + 1)
        };

        Assert.False(ShellEnvironment.Validate(environment).Ok);
    }

    [Fact]
    public void ValuesOverTheTotalCap_AreRefused()
    {
        var value = new string('x', ShellEnvironment.MaxValueLength);
        var environment = Enumerable.Range(0, (ShellEnvironment.MaxTotalLength / ShellEnvironment.MaxValueLength) + 1)
            .ToDictionary(i => $"ELING_TEST_{i}", _ => value);

        Assert.False(ShellEnvironment.Validate(environment).Ok);
    }
}
