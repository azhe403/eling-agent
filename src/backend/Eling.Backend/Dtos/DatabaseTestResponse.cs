namespace Eling.Backend.Dtos;

public sealed record DatabaseTestResponse(
    bool Ok,
    string Message,
    long LatencyMs);
