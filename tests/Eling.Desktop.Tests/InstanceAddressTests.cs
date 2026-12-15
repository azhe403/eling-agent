using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>
/// The address a per-instance service talks to: a remote instance must never
/// silently fall back to the local backend.
/// </summary>
public sealed class InstanceAddressTests
{
    private sealed class NoopLocalBackend : ILocalBackend
    {
        public Task<string?> ProbeAsync(int[] ports, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public Task<string> EnsureRunningAsync(CancellationToken cancellationToken)
            => Task.FromResult("http://127.0.0.1:4417");
    }

    [Fact]
    public void Remote_WithoutResolvedAddress_UsesItsOwnUrl()
    {
        // Arrange - a remote instance whose connection has not resolved yet
        var instance = new ElingInstance("remote-1", "Office", "http://192.168.1.10:4417");
        var address = new InstanceAddress(new InstanceConnection(instance, new NoopLocalBackend()));

        // Act / Assert - never the local default
        Assert.Equal("http://192.168.1.10:4417", address.Current);
    }

    [Fact]
    public void Local_WithoutResolvedAddress_UsesTheLocalDefault()
    {
        // Arrange
        var instance = new ElingInstance("local-1", "This PC", null);
        var address = new InstanceAddress(new InstanceConnection(instance, new NoopLocalBackend()));

        // Act / Assert
        Assert.Equal("http://127.0.0.1:4417", address.Current);
    }
}
