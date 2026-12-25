using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

public sealed record ApprovalAnswer(
    ApprovalDecision Decision,
    string? Note);
