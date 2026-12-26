namespace Eling.Backend.Agent.Services;

/// <summary>A provider request that cannot be applied; the message is written for the user.</summary>
public sealed class ProviderRequestException(string message, bool isConflict = false) : Exception(message)
{
    /// <summary>True when the client's view is out of date, so it has to reload instead of correcting a value.</summary>
    public bool IsConflict { get; } = isConflict;
}
