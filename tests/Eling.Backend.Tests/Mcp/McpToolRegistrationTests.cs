using System.Reflection;
using Eling.Backend.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Xunit;

namespace Eling.Backend.Tests.Mcp;

/// <summary>
/// Keeps the explicit tool registration in step with the [McpServerTool] methods
/// of every [McpServerToolType] class, so a new tool cannot be left unregistered.
/// </summary>
public sealed class McpToolRegistrationTests
{
    [Fact]
    public void WithElingTools_RegistersEveryAttributedToolMethod()
    {
        var attributedMethods = typeof(McpToolRegistration).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Count(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null);

        var services = new ServiceCollection();
        services.AddMcpServer().WithElingTools();
        using var provider = services.BuildServiceProvider();
        var registered = provider.GetServices<McpServerTool>().Count();

        Assert.NotEqual(0, attributedMethods);
        Assert.Equal(attributedMethods, registered);
    }
}
