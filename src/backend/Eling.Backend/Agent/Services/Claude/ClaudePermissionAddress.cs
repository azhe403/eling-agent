using System.Net;
using Eling.Backend.Endpoints;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>Reads the addresses the running web server really listens on.</summary>
public sealed class ClaudePermissionAddress(IServiceProvider services) : IClaudePermissionAddress
{
    public Uri? Find()
    {
        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        return addresses
            .Select(BindingAddress.Parse)
            .Where(address => address.Scheme == Uri.UriSchemeHttp && !address.IsUnixPipe && !address.IsNamedPipe)
            .Select(ToLoopback)
            .OfType<Uri>()
            // IPv4 first, which every computer has.
            .OrderBy(uri => uri.HostNameType == UriHostNameType.IPv6)
            .FirstOrDefault();
    }

    private static Uri? ToLoopback(BindingAddress address)
    {
        var host = address.Host.Trim('[', ']');
        if (host is "+" or "*" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return Build(IPAddress.Loopback, address.Port);
        }

        if (!IPAddress.TryParse(host, out var ip))
        {
            return null;
        }

        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return Build(ip.Equals(IPAddress.Any) ? IPAddress.Loopback : IPAddress.IPv6Loopback, address.Port);
        }

        return IPAddress.IsLoopback(ip) ? Build(ip, address.Port) : null;
    }

    private static Uri Build(IPAddress ip, int port) => new($"http://{new IPEndPoint(ip, port)}{ClaudePermissionEndpoints.Path}");
}
