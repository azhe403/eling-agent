using System.Collections.Generic;

namespace Eling.Desktop.Services;

/// <summary>The on-disk shape of the Access credentials file: one token per instance id.</summary>
public sealed record CredentialDocument(
    Dictionary<string, AccessToken>? Tokens);
