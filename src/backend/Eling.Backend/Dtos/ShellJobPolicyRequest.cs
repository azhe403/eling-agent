namespace Eling.Backend.Dtos;

/// <summary>
/// Request to change a job's restart policy. A string, not the enum, so an
/// unknown name is a plain 400 from the endpoint instead of a binder failure.
/// </summary>
public sealed record ShellJobPolicyRequest(string? Policy = null);
