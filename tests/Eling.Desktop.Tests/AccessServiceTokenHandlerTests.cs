using System.Net;
using System.Net.Http;
using System.Text;
using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>The Access headers go only to the instance's HTTPS origin, and an Access refusal surfaces as one error.</summary>
public sealed class AccessServiceTokenHandlerTests : IDisposable
{
    private const string InstanceId = "remote-1";
    private const string ClientId = "test-client-id.access";
    private const string ClientSecret = "test-secret-value";
    private static readonly Uri Origin = new("https://eling.example.test/");
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, $"access-handler-{Guid.NewGuid():N}");
    private readonly AccessCredentialStore _credentials;

    public AccessServiceTokenHandlerTests()
    {
        _credentials = new AccessCredentialStore(_directory);
        _credentials.SaveToken(InstanceId, new AccessToken(ClientId, ClientSecret));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private HttpClient CreateClient(HttpMessageHandler inner, string instanceId = InstanceId) =>
        new(new AccessServiceTokenHandler(Origin, () => _credentials.GetToken(instanceId)) { InnerHandler = inner })
        {
            BaseAddress = Origin,
        };

    private static HttpResponseMessage Json() =>
        new(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };

    [Fact]
    public async Task SameHttpsOrigin_GetsBothHeaders()
    {
        var inner = new CapturingHandler(_ => Json());
        using var client = CreateClient(inner);

        await client.GetAsync("api/events/memories");

        var request = Assert.Single(inner.Requests);
        Assert.Equal(ClientId, request.Headers.GetValues(AccessServiceTokenHandler.ClientIdHeader).Single());
        Assert.Equal(ClientSecret, request.Headers.GetValues(AccessServiceTokenHandler.ClientSecretHeader).Single());
    }

    [Fact]
    public async Task InstanceWithoutStoredToken_GetsNoHeaders()
    {
        var inner = new CapturingHandler(_ => Json());
        using var client = CreateClient(inner, instanceId: "unsaved");

        await client.GetAsync("api/events/memories");

        Assert.False(Assert.Single(inner.Requests).Headers.Contains(AccessServiceTokenHandler.ClientSecretHeader));
    }

    [Fact]
    public async Task OtherHost_GetsNoHeaders()
    {
        var inner = new CapturingHandler(_ => Json());
        using var client = CreateClient(inner);

        await client.GetAsync(new Uri("https://other.example.test/health"));

        var request = Assert.Single(inner.Requests);
        Assert.False(request.Headers.Contains(AccessServiceTokenHandler.ClientIdHeader));
        Assert.False(request.Headers.Contains(AccessServiceTokenHandler.ClientSecretHeader));
    }

    [Fact]
    public async Task PlainHttpOnSameHost_GetsNoHeaders()
    {
        var inner = new CapturingHandler(_ => Json());
        using var client = CreateClient(inner);

        await client.GetAsync(new Uri("http://eling.example.test/health"));

        Assert.False(Assert.Single(inner.Requests).Headers.Contains(AccessServiceTokenHandler.ClientSecretHeader));
    }

    [Fact]
    public async Task RedirectFromOrigin_IsRefusedWithoutFollowing()
    {
        var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        redirect.Headers.Location = new Uri("https://login.example.test/cdn-cgi/access/login");
        using var client = CreateClient(new CapturingHandler(_ => redirect));

        var error = await Assert.ThrowsAsync<AccessRefusedException>(() => client.GetAsync("api/events/memories"));

        Assert.Equal(AccessRefusedException.UserMessage, error.Message);
        Assert.DoesNotContain(ClientSecret, error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Unauthorized_OrForbidden_IsRefused(HttpStatusCode status)
    {
        using var client = CreateClient(new CapturingHandler(_ => new HttpResponseMessage(status)));

        await Assert.ThrowsAsync<AccessRefusedException>(() => client.GetAsync("api/events/memories"));
    }

    [Fact]
    public async Task HtmlInsteadOfJson_IsRefused()
    {
        var html = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>Sign in</html>", Encoding.UTF8, "text/html"),
        };
        using var client = CreateClient(new CapturingHandler(_ => html));

        await Assert.ThrowsAsync<AccessRefusedException>(() => client.GetAsync("api/aggregated/memories"));
    }

    [Fact]
    public async Task RefusedApiCall_ReturnsTheAccessMessageNotTheGenericOne()
    {
        var api = new ElingApiClient(() => Origin.ToString(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => CreateClient(new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))),
        };

        var result = await api.GetChatProvidersAsync();

        Assert.Equal(ApiFailure.AccessRefused, result.Failure);
        Assert.Equal(AccessRefusedException.UserMessage, result.Error);
    }

    [Fact]
    public async Task AccessMarkedResponse_WithoutStoredToken_IsAccessRequired()
    {
        var marked = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("<html>Access</html>", Encoding.UTF8, "text/html"),
        };
        marked.Headers.Add("cf-access-domain", "team.example.test");
        using var client = CreateClient(new CapturingHandler(_ => marked), instanceId: "unsaved");

        var error = await Assert.ThrowsAsync<AccessRequiredException>(() => client.GetAsync("api/events/memories"));

        Assert.Equal(AccessRequiredException.UserMessage, error.Message);
    }

    [Fact]
    public async Task AccessLoginRedirect_WithoutStoredToken_IsAccessRequired()
    {
        var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        redirect.Headers.Location = new Uri("https://team.cloudflareaccess.com/cdn-cgi/access/login");
        using var client = CreateClient(new CapturingHandler(_ => redirect), instanceId: "unsaved");

        await Assert.ThrowsAsync<AccessRequiredException>(() => client.GetAsync("api/events/memories"));
    }

    [Fact]
    public async Task PlainForbidden_WithoutStoredToken_IsNotMislabelled()
    {
        using var client = CreateClient(new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)), instanceId: "unsaved");

        var response = await client.GetAsync("api/events/memories");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
