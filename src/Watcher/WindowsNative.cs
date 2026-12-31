using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Wallpaperer.Watcher;

[SupportedOSPlatform("windows")]
internal sealed class WindowsMonitors : IWatchedMonitors
{
    private delegate bool EnumProc(nint monitor, nint dc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, EnumProc callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string device, int index, ref DisplayDevice info, int flags);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint context);

    /// <summary>Report physical pixels, as Avalonia does in the window.</summary>
    public static void UsePhysicalPixels() => SetProcessDpiAwarenessContext(-4);

    public Task<IReadOnlyList<WatchedMonitor>> ReadAsync(CancellationToken cancellationToken)
    {
        var found = new List<WatchedMonitor>();
        EnumProc callback = (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref info))
                found.Add(new WatchedMonitor(info.Device, Identify(info.Device),
                    info.Left, info.Top, info.Right - info.Left, info.Bottom - info.Top));
            return true;
        };
        EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);
        return Task.FromResult<IReadOnlyList<WatchedMonitor>>(found);
    }

    private static string? Identify(string adapter)
    {
        for (var i = 0; ; i++)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevicesW(adapter, i, ref device, 1 /* EDD_GET_DEVICE_INTERFACE_NAME */))
                return null;
            if ((device.Flags & 1) == 0 || string.IsNullOrEmpty(device.Id))
                continue;

            // \\?\DISPLAY#GSM5B09#5&1234&0&UID4352#{guid}
            var parts = device.Id.Split('#');
            if (parts.Length >= 3)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(
                        $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
                    if (key?.GetValue("EDID") is byte[] edid && MonitorIdentity.FromEdid(edid) is { } id)
                        return id;
                }
                catch (Exception exception) when (exception is System.Security.SecurityException or IOException or UnauthorizedAccessException)
                {
                }
            }

            return "win:" + device.Id;
        }
    }
}

/// <summary>A hidden top-level window that receives display changes and owns the tray icon.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTray
{
    private const uint WmDestroy = 0x0002, WmClose = 0x0010, WmDisplayChange = 0x007E, WmDeviceChange = 0x0219;
    private const uint WmTray = 0x8001, WmHide = 0x8002, WmShow = 0x8003;
    private const int WmLeftUp = 0x0202, WmRightUp = 0x0205;

    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint Style;
        public WndProc Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIcon
    {
        public int Size;
        public nint Hwnd;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WndClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIcon data);
    [DllImport("user32.dll")] private static extern nint CreateIconFromResourceEx(byte[] bits, int size, bool icon, int version, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint LoadIconW(nint instance, nint name);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nint id, string text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);

    private readonly WndProc _proc;
    private readonly IReadOnlyList<TrayItem> _items;
    private readonly Action _changed;
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly nint _hwnd;
    private NotifyIcon _icon;
    private bool _visible = true;

    public WindowsTray(IReadOnlyList<TrayItem> items, Action changed, bool visible = true)
    {
        _items = items;
        _changed = changed;
        _proc = Handle;
        var instance = GetModuleHandleW(null);
        var wc = new WndClass { Proc = _proc, Instance = instance, ClassName = "WallpapererWatcher" };
        RegisterClassW(ref wc);
        // A real top-level window: message-only windows miss broadcast display changes.
        _hwnd = CreateWindowExW(0, wc.ClassName, "Wallpaperer watcher", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        _icon = new NotifyIcon
        {
            Size = Marshal.SizeOf<NotifyIcon>(), Hwnd = _hwnd, Id = 1, Flags = 1 | 2 | 4, Callback = WmTray,
            Icon = LoadIcon(), Tip = "Wallpaperer", Info = "", InfoTitle = "",
        };
        _visible = visible;
        if (visible)
            Shell_NotifyIconW(0, ref _icon);
    }

    private static nint LoadIcon()
    {
        using var stream = typeof(WindowsTray).Assembly.GetManifestResourceStream("tray.png");
        if (stream is not null)
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();
            var icon = CreateIconFromResourceEx(bytes, bytes.Length, true, 0x00030000, 32, 32, 0);
            if (icon != 0)
                return icon;
        }

        return LoadIconW(0, 32512);
    }

    public void Run()
    {
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    /// <summary>Lets the running window take the focus this process got from the tray click.</summary>
    public static void PassForeground() => AllowSetForegroundWindow(-1 /* ASFW_ANY */);

    public void SetVisible(bool visible) => PostMessageW(_hwnd, visible ? WmShow : WmHide, 0, 0);

    public void Close() => PostMessageW(_hwnd, WmClose, 0, 0);

    private nint Handle(nint hwnd, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WmDisplayChange:
            case WmDeviceChange:
                _changed();
                break;
            case WmTray when ((int)lParam & 0xFFFF) is WmLeftUp or WmRightUp:
                ShowMenu();
                return 0;
            case WmHide:
                Remove();
                return 0;
            case WmShow:
                Add();
                return 0;
            case WmClose:
                Remove();
                DestroyWindow(hwnd);
                return 0;
            case WmDestroy:
                PostQuitMessage(0);
                return 0;
            default:
                if (message == _taskbarCreated && _visible)
                    Shell_NotifyIconW(0, ref _icon);
                break;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void Add()
    {
        if (!_visible)
            Shell_NotifyIconW(0, ref _icon);
        _visible = true;
    }

    private void Remove()
    {
        if (_visible)
            Shell_NotifyIconW(2, ref _icon);
        _visible = false;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        for (var i = 0; i < _items.Count; i++)
            AppendMenuW(menu, 0, i + 1, _items[i].Label);
        GetCursorPos(out var point);
        SetForegroundWindow(_hwnd);
        var chosen = TrackPopupMenu(menu, 0x100 | 0x2 /* RETURNCMD | RIGHTBUTTON */, point.X, point.Y, 0, _hwnd, 0);
        DestroyMenu(menu);
        if (chosen > 0)
            _items[chosen - 1].Run();
    }
}
