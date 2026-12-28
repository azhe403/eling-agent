using System.Diagnostics;
using Eling.Backend.Dtos;
using Eling.Core.Database;

namespace Eling.Backend.Database;

/// <summary>
/// The test-connection answer for a RabbitMQ connection: one authenticated call to
/// the management API. A rejected password or an unreachable broker is a failure
/// with the broker's own safe reason; a user who sees no vhost at all also fails.
/// </summary>
public static class RabbitMqConnectionTester
{
    public static async Task<DatabaseTestResponse> TestAsync(
        IRabbitMqManagementService service,
        DatabaseConnection connection,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var vhosts = await service.ListVhostsAsync(connection, ct);
            sw.Stop();
            var latency = sw.ElapsedMilliseconds;
            if (vhosts.Count == 0)
            {
                return new DatabaseTestResponse(false, "authenticated, but this user can see no vhost", latency);
            }

            var note = vhosts.Any(v => v.Name == "/")
                ? string.Empty
                : "; the default vhost '/' is not visible to this user, so rmq_* tools need an explicit vhost";
            return new DatabaseTestResponse(
                true,
                $"connected to the RabbitMQ management API; {vhosts.Count} vhost(s) visible{note}",
                latency);
        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            return new DatabaseTestResponse(false, ex.Detail, sw.ElapsedMilliseconds);
        }
        catch (ArgumentException ex)
        {
            sw.Stop();
            return new DatabaseTestResponse(false, ex.Message, sw.ElapsedMilliseconds);
        }
    }
}
