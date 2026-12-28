using Eling.Backend.Shell;
using Eling.Core.Shell;
using Xunit;

namespace Eling.Backend.Tests.Shell;

public sealed class ShellJobRestartPolicyChangeTests
{
    [Theory]
    [InlineData("Off", ShellJobRestartPolicy.Off)]
    [InlineData("always", ShellJobRestartPolicy.Always)]
    [InlineData("UNLESSSTOPPED", ShellJobRestartPolicy.UnlessStopped)]
    [InlineData("onFailure", ShellJobRestartPolicy.OnFailure)]
    public void Parse_AcceptsEachNameCaseInsensitively(string name, ShellJobRestartPolicy expected)
        => Assert.Equal(expected, ShellJobRestartPolicyChange.Parse(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("1, 2")]
    [InlineData("Always OnFailure")]
    [InlineData("Restart")]
    public void Parse_RejectsNumbersCombinationsAndUnknownNames(string? name)
        => Assert.Null(ShellJobRestartPolicyChange.Parse(name));

    [Fact]
    public void Names_ListsTheFourPoliciesInDeclarationOrder()
        => Assert.Equal("Off, Always, UnlessStopped, OnFailure", ShellJobRestartPolicyChange.Names);
}
