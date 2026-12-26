using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// Native Windows toast for the desktop app: a hidden notification-area icon
/// whose balloon Windows renders as a real toast (Action Center). This is the
/// only OS-level path Avalonia 12 exposes - <c>TrayIcon</c> has no balloon API
/// and <c>WindowNotificationManager</c> is in-window only - and it needs no
/// package identity or extra package.
///
/// <para>
/// Windows only. Every native call is guarded and every failure is logged and
/// degrades to "no toast"; showing a notification must never crash the app.
/// </para>
/// </summary>
public sealed class WindowsBalloonToastService : INativeToastService, IDisposable
{
    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint NifState = 0x08;
    private const uint NifInfo = 0x10;
    private const uint NisHidden = 0x01;
    private const uint NimAdd = 0x00;
    private const uint NimModify = 0x01;
    private const uint NimDelete = 0x02;
    private const uint NiifInfo = 0x01;
    private const int IdiApplication = 32512;
    private const uint WmApp = 0x8000;
    private const uint CallbackMessage = WmApp + 1;
    private const int MaxTip = 127;
    private const int MaxTitle = 63;
    private const int MaxInfo = 255;

    private static readonly IntPtr HwndMessage = new(-3);

    private readonly ILogger<WindowsBalloonToastService>? _logger;
    private readonly object _lock = new();
    private WindowProc? _windowProc;
    private IntPtr _window;
    private bool _iconAdded;
    private bool _disposed;

    public WindowsBalloonToastService(ILogger<WindowsBalloonToastService>? logger = null)
    {
        _logger = logger;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>A balloon of a hidden icon reports no click this app listens to.</summary>
    public event Action? Clicked
    {
        add { }
        remove { }
    }

    public Task CheckAsync() => Task.CompletedTask;

    public Task<string?> ShowAsync(string title, string message) =>
        Task.FromResult(Show(title, message) ? null : "The system did not accept the notification.");

    private bool Show(string title, string message)
    {
        if (!IsSupported) return false;

        try
        {
            lock (_lock)
            {
                if (_disposed || !EnsureIcon())
                {
                    return false;
                }

                var data = CreateData();
                data.uFlags = NifInfo;
                data.szInfoTitle = Truncate(title, MaxTitle);
                data.szInfo = Truncate(message, MaxInfo);
                data.dwInfoFlags = NiifInfo;
                if (Shell_NotifyIcon(NimModify, ref data))
                {
                    return true;
                }

                _logger?.LogDebug(
                    "Shell_NotifyIcon refused the balloon (error {Error}).",
                    Marshal.GetLastWin32Error());
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Showing a native toast failed.");
            return false;
        }
    }

    /// <summary>Creates the message-only window and the hidden icon once, lazily.</summary>
    private bool EnsureIcon()
    {
        if (_iconAdded) return true;

        _windowProc = (hwnd, msg, wParam, lParam) => DefWindowProc(hwnd, msg, wParam, lParam);
        var hInstance = GetModuleHandle(null);
        var windowClass = new WindowClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WindowClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_windowProc),
            hInstance = hInstance,
            lpszClassName = "ElingToastWindow",
        };

        if (RegisterClassEx(ref windowClass) == 0)
        {
            _logger?.LogDebug("Registering the toast window class failed (error {Error}).", Marshal.GetLastWin32Error());
            return false;
        }

        _window = CreateWindowEx(
            0,
            "ElingToastWindow",
            "Eling",
            0,
            0,
            0,
            0,
            0,
            HwndMessage,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);
        if (_window == IntPtr.Zero)
        {
            _logger?.LogDebug("Creating the toast window failed (error {Error}).", Marshal.GetLastWin32Error());
            return false;
        }

        var data = CreateData();
        data.uFlags = NifMessage | NifIcon | NifTip | NifState;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = LoadIcon(IntPtr.Zero, new IntPtr(IdiApplication));
        data.szTip = Truncate("Eling", MaxTip);
        data.dwState = NisHidden;
        data.dwStateMask = NisHidden;
        if (!Shell_NotifyIcon(NimAdd, ref data))
        {
            _logger?.LogDebug("Adding the hidden notification icon failed (error {Error}).", Marshal.GetLastWin32Error());
            return false;
        }

        _iconAdded = true;
        return true;
    }

    private NotifyIconData CreateData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window,
        uID = 1,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private static string Truncate(string value, int max) =>
        string.IsNullOrEmpty(value) || value.Length <= max ? value ?? string.Empty : value[..max];

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_iconAdded)
                {
                    var data = CreateData();
                    Shell_NotifyIcon(NimDelete, ref data);
                    _iconAdded = false;
                }

                if (_window != IntPtr.Zero)
                {
                    DestroyWindow(_window);
                    _window = IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Releasing the native toast icon failed.");
            }
        }
    }

    private delegate IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WindowClassEx lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
