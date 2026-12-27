using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Eling.Backend.Tests;

/// <summary>The backend's IHttpClientFactory, for tests that construct a gateway directly.</summary>
internal static class TestHttpClientFactory
{
    public static IHttpClientFactory Instance { get; } = new ServiceCollection()
        .AddHttpClient()
        .BuildServiceProvider()
        .GetRequiredService<IHttpClientFactory>();
}
