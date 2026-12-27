namespace Eling.Desktop.Models;

/// <summary>What a delete question named: nothing else may be deleted on its answer.</summary>
public sealed record RedisDeleteTarget(
    string ConnectionId,
    int Database,
    string Name);
