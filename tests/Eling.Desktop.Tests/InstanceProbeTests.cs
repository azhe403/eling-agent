using System.Net;
using System.Net.Http;
using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>A one-off probe with typed values: the verdict mapping, and the token going only to the HTTPS origin.</summary>
public sealed class InstanceProbeTests
{
    private const string ClientId = "test-client-id.access";
    private const string ClientSecret = "test-secret-value";
    private static readonly Uri Origin = new("https://eling.example.test");

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("unreachable");
    }

    [Fact]
    public async Task Answers200_IsOnline_AndSendsTheTypedTokenToTheHttpsOrigin()
    {
        var inner = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        var status = await InstanceProbe.ProbeAsync(Origin, new AccessToken(ClientId, ClientSecret), CancellationToken.None, inner);

        Assert.Equal(InstanceStatus.Online, status);
        var request = Assert.Single(inner.Requests);
        Assert.Equal("/health", request.RequestUri!.AbsolutePath);
        Assert.Equal(ClientSecret, request.Headers.GetValues(AccessServiceTokenHandler.ClientSecretHeader).Single());
    }

    [Fact]
    public async Task Forbidden_WithTypedToken_IsAccessRefused()
    {
        var inner = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var status = await InstanceProbe.ProbeAsync(Origin, new AccessToken(ClientId, ClientSecret), CancellationToken.None, inner);

        Assert.Equal(InstanceStatus.AccessRefused, status);
    }

    [Fact]
    public async Task AccessMarkedForbidden_WithoutToken_IsAccessRequired()
    {
        var marked = new HttpResponseMessage(HttpStatusCode.Forbidden);
        marked.Headers.Add("cf-access-domain", "team.example.test");
        var inner = new CapturingHandler(_ => marked);

        var status = await InstanceProbe.ProbeAsync(Origin, null, CancellationToken.None, inner);

        Assert.Equal(InstanceStatus.AccessRequired, status);
    }

    [Fact]
    public async Task PlainForbidden_WithoutToken_IsNotMislabelled()
    {
        var inner = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var status = await InstanceProbe.ProbeAsync(Origin, null, CancellationToken.None, inner);

        Assert.Equal(InstanceStatus.Offline, status);
    }

    [Fact]
    public async Task Unreachable_IsOffline()
    {
        var status = await InstanceProbe.ProbeAsync(Origin, null, CancellationToken.None, new UnreachableHandler());

        Assert.Equal(InstanceStatus.Offline, status);
    }

    [Fact]
    public void VerdictText_NeverContainsTheSecret()
    {
        foreach (var status in Enum.GetValues<InstanceStatus>())
        {
            Assert.DoesNotContain(ClientSecret, InstanceVerdicts.Describe(status));
        }
    }
}
