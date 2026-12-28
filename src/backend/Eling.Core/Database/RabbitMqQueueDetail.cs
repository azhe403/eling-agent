using System.Text.Json;

namespace Eling.Core.Database;

/// <summary>One queue with its declared arguments and the bindings that point at it.</summary>
public sealed record RabbitMqQueueDetail(
    RabbitMqQueueInfo Queue,
    JsonElement Arguments,
    IReadOnlyList<RabbitMqBindingInfo> Bindings);
