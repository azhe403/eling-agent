using System.Net.Sockets;

using Eling.Backend.Bootstrap;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// A DI validation failure is the same on every attempt, so the HTTP loop
/// exits instead of retrying with jitter; anything else keeps retrying.
/// </summary>
public class HttpLoopDeterministicStartupTests
{
    [Fact]
    public void ServiceProviderValidationFailure_IsDeterministic()
    {
        var ex = new InvalidOperationException(
            "Some services are not able to construct 'Eling.Backend.Notifications.WebPushDispatcher' "
            + "(ServiceType: Eling.Backend.Notifications.WebPushDispatcher Lifetime: Singleton "
            + "ImplementationType: Eling.Backend.Notifications.WebPushDispatcher): "
            + "Unable to resolve service for type 'Eling.Core.Notifications.IWebPushSubscriptionStore' "
            + "while attempting to activate 'Eling.Backend.Notifications.WebPushDispatcher'.");

        Assert.True(HttpLoop.IsDeterministicStartupFailure(ex));
    }

    [Fact]
    public void UnableToResolveService_IsDeterministic()
    {
        Assert.True(HttpLoop.IsDeterministicStartupFailure(
            new InvalidOperationException("Unable to resolve service for type 'X' while attempting to activate 'Y'.")));
    }

    [Fact]
    public void AggregateException_IsUnwrapped()
    {
        var aggregate = new AggregateException(
            new InvalidOperationException("Something else"),
            new InvalidOperationException(
                "Error while validating the service descriptor 'ServiceType: X Lifetime: Singleton ImplementationType: Y'"));

        Assert.True(HttpLoop.IsDeterministicStartupFailure(aggregate));
    }

    [Fact]
    public void TransientOrUnrelatedFailures_AreNotDeterministic()
    {
        Assert.False(HttpLoop.IsDeterministicStartupFailure(
            new SocketException((int)SocketError.AddressAlreadyInUse)));
        Assert.False(HttpLoop.IsDeterministicStartupFailure(
            new IOException("The process cannot access the file because it is being used by another process")));
        Assert.False(HttpLoop.IsDeterministicStartupFailure(
            new InvalidOperationException("The dashboard owner lease expired")));
        Assert.False(HttpLoop.IsDeterministicStartupFailure(
            new AggregateException(new TimeoutException("The approval gate is busy"))));
    }
}
