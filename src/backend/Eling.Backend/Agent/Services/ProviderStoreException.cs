namespace Eling.Backend.Agent.Services;

/// <summary>The provider list could not be written, so the change was not applied.</summary>
public sealed class ProviderStoreException(string message, Exception? innerException = null) : Exception(message, innerException);
