using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>A backend that answers by "METHOD /path". An unknown route answers 404.</summary>
public sealed class PageTestBackend : HttpMessageHandler
{
    public Dictionary<string, string> Answers { get; } = [];
    public Dictionary<string, HttpStatusCode> Status { get; } = [];

    /// <summary>How often a route fails to answer before it works again.</summary>
    public Dictionary<string, int> Unreachable { get; } = [];

    public Dictionary<string, string> Bodies { get; } = [];
    public List<string> Requests { get; } = [];

    public ElingApiClient Api() => new(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
    {
        HttpClientFactory = () => new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        Requests.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
        if (request.Content is not null) Bodies[route] = await request.Content.ReadAsStringAsync(cancellationToken);
        if (Unreachable.GetValueOrDefault(route) > 0)
        {
            Unreachable[route]--;
            throw new HttpRequestException("gone");
        }

        var status = Status.GetValueOrDefault(route, Answers.ContainsKey(route) ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = JsonNode.Parse(Answers.GetValueOrDefault(route, "null")) };
        return new HttpResponseMessage(status) { Content = new StringContent(envelope.ToJsonString()) };
    }
}
