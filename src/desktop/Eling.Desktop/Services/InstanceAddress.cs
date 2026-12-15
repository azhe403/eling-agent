namespace Eling.Desktop.Services;

/// <summary>
/// The address this instance's services talk to: whatever its connection last
/// resolved, else the instance's own address, else the local default. A remote
/// instance never falls back to the local backend - that would send its calls
/// to the wrong machine while the UI still says it is disconnected.
/// </summary>
public sealed class InstanceAddress(InstanceConnection connection)
{
    public string Current => connection.BaseUrl
        ?? connection.Instance.Url
        ?? "http://127.0.0.1:4417";
}
