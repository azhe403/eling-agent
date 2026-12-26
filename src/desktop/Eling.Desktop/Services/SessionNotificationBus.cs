using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Eling.Desktop.Services;

/// <summary>
/// Talks to the notification service on the session bus. Every value is sent as a typed D-Bus value,
/// so no text is ever read as a command or an option. The library comes with Avalonia.
/// </summary>
public sealed class SessionNotificationBus(ILogger<SessionNotificationBus> logger) : INotificationBus, IDisposable
{
    private const string Service = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DBusConnection? _connection;
    private bool _isDisposed;

    public event Action<uint, string>? ActionInvoked;

    public async Task<IReadOnlyList<string>> GetCapabilitiesAsync()
    {
        var connection = await ConnectAsync();
        return await connection.CallMethodAsync(CreateCapabilitiesCall(connection), static (message, _) => message.GetBodyReader().ReadArrayOfString());
    }

    public async Task<uint> NotifyAsync(string title, string body, string[] actions)
    {
        var connection = await ConnectAsync();
        return await connection.CallMethodAsync(CreateNotifyCall(connection, title, body, actions), static (message, _) => message.GetBodyReader().ReadUInt32());
    }

    /// <summary>One connection, opened when it is needed and again after it was lost.</summary>
    private async Task<DBusConnection> ConnectAsync()
    {
        await _gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_connection is { } open) return open;
            var address = DBusAddress.Session ?? throw new InvalidOperationException("There is no session bus.");
            var connection = new DBusConnection(address);
            try
            {
                await connection.ConnectAsync();
                await connection.WatchSignalAsync<KeyValuePair<uint, string>>(
                    Service,
                    ObjectPath,
                    Service,
                    "ActionInvoked",
                    static (message, _) =>
                    {
                        var reader = message.GetBodyReader();
                        return new KeyValuePair<uint, string>(reader.ReadUInt32(), reader.ReadString());
                    },
                    OnActionInvoked,
                    ObserverFlags.None);
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            _connection = connection;
            _ = ForgetWhenLostAsync(connection);
            return connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnActionInvoked(Notification<KeyValuePair<uint, string>> signal)
    {
        if (signal.HasValue) ActionInvoked?.Invoke(signal.Value.Key, signal.Value.Value);
    }

    private async Task ForgetWhenLostAsync(DBusConnection connection)
    {
        try
        {
            if (await connection.DisconnectedAsync() is { } reason) logger.LogInformation(reason, "The session bus connection for notifications ended");
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Watching the session bus connection failed");
        }

        Interlocked.CompareExchange(ref _connection, null, connection);
    }

    private static MessageBuffer CreateCapabilitiesCall(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Service, member: "GetCapabilities");
        return writer.CreateMessage();
    }

    private static MessageBuffer CreateNotifyCall(DBusConnection connection, string title, string body, string[] actions)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Service, signature: "susssasa{sv}i", member: "Notify");
        writer.WriteString("Eling");
        // A new notification, without an icon of its own.
        writer.WriteUInt32(0);
        writer.WriteString("");
        writer.WriteString(title);
        writer.WriteString(body);
        writer.WriteArray(actions);
        writer.WriteDictionary(new Dictionary<string, VariantValue>());
        // The service decides how long it stays.
        writer.WriteInt32(-1);
        return writer.CreateMessage();
    }

    public void Dispose()
    {
        _isDisposed = true;
        Interlocked.Exchange(ref _connection, null)?.Dispose();
    }
}
