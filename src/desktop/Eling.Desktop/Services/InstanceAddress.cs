namespace Eling.Desktop.Services;

/// <summary>
/// The address this instance's services talk to: whatever its connection last
/// resolved, or the local default before the first resolve.
/// </summary>
public sealed class InstanceAddress(InstanceConnection connection)
{
    public string Current => connection.BaseUrl ?? "http://127.0.0.1:4417";
}
