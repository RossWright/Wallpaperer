using System.Runtime.InteropServices;
using System.Text.Json;
using Wallpaperer.Services;

namespace Wallpaperer.Watcher;

/// <summary>Reads monitors without a window: Mutter when reachable, otherwise XRandR (the snap case).</summary>
public sealed class LinuxMonitors(IProcessRunner processes) : IWatchedMonitors
{
    public bool UsesMutter { get; private set; }

    internal static readonly string[] MutterStateArguments =
    [
        "--user", "--timeout=5", "--json=short", "call", "org.gnome.Mutter.DisplayConfig",
        "/org/gnome/Mutter/DisplayConfig", "org.gnome.Mutter.DisplayConfig", "GetCurrentState",
    ];

    public async Task<IReadOnlyList<WatchedMonitor>> ReadAsync(CancellationToken cancellationToken)
    {
        var edids = MonitorIdentity.ReadSysfs();
        if (!UserHome.IsSnap)
        {
            try
            {
                var result = await processes.RunAsync("busctl", MutterStateArguments, cancellationToken);
                if (result.ExitCode == 0)
                {
                    UsesMutter = true;
                    return FromMutter(result.StandardOutput, edids);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }

            // Mixing sources would make one desk look like two layouts.
            if (UsesMutter)
                return [];
        }

        return XRandr.Read().Select(m => m with
        {
            HardwareId = m.HardwareId ?? edids.GetValueOrDefault(MonitorIdentity.NormalizeConnector(m.Connector)),
        }).ToList();
    }

    public static List<WatchedMonitor> FromMutter(string json, IReadOnlyDictionary<string, string> edids)
    {
        var devices = MutterDisplayConfigParser.Parse(json);
        if (devices.Count == 0)
            return [];

        var ids = new Dictionary<string, string?>(StringComparer.Ordinal);
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            var data = root.ValueKind == JsonValueKind.Object ? root.GetProperty("data") : root;
            foreach (var monitor in data[1].EnumerateArray())
            {
                var spec = monitor[0];
                if (spec[0].GetString() is { } connector && spec.GetArrayLength() >= 4)
                    ids[connector] = MonitorIdentity.FromMutter(spec[1].GetString(), spec[2].GetString(), spec[3].GetString());
            }
        }

        var canvas = SpanLayout.Measure(devices);
        return canvas.Rectangles.Select(r => new WatchedMonitor(
            r.Connector,
            edids.GetValueOrDefault(MonitorIdentity.NormalizeConnector(r.Connector)) ?? ids.GetValueOrDefault(r.Connector),
            r.Left, r.Top, r.Width, r.Height)).ToList();
    }
}

internal static class XRandr
{
    private const string X11 = "libX11.so.6";
    private const string Randr = "libXrandr.so.2";

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public nint Name;
        public int Primary, Automatic, OutputCount, X, Y, Width, Height, MmWidth, MmHeight;
        public nint Outputs;
    }

    [DllImport(X11)] private static extern nint XOpenDisplay(nint name);
    [DllImport(X11)] private static extern int XCloseDisplay(nint display);
    [DllImport(X11)] private static extern nint XDefaultRootWindow(nint display);
    [DllImport(X11)] private static extern nint XGetAtomName(nint display, nint atom);
    [DllImport(X11)] private static extern nint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport(X11)] private static extern int XFree(nint data);
    [DllImport(X11)] private static extern int XNextEvent(nint display, byte[] ev);
    [DllImport(Randr)] private static extern int XRRQueryExtension(nint display, out int eventBase, out int errorBase);
    [DllImport(Randr)] private static extern int XRRQueryVersion(nint display, ref int major, ref int minor);
    [DllImport(Randr)] private static extern nint XRRGetMonitors(nint display, nint window, int active, out int count);
    [DllImport(Randr)] private static extern void XRRFreeMonitors(nint monitors);
    [DllImport(Randr)] private static extern void XRRSelectInput(nint display, nint window, int mask);
    [DllImport(Randr)] private static extern int XRRGetOutputProperty(nint display, nint output, nint property,
        nint offset, nint length, int delete, int pending, nint type,
        out nint actualType, out int format, out nint items, out nint after, out nint data);

    public static List<WatchedMonitor> Read()
    {
        var result = new List<WatchedMonitor>();
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return result;
        try
        {
            var display = XOpenDisplay(0);
            if (display == 0)
                return result;
            try
            {
                int major = 1, minor = 5;
                if (XRRQueryExtension(display, out _, out _) == 0 || XRRQueryVersion(display, ref major, ref minor) == 0
                    || (major == 1 && minor < 5))
                    return result;

                var edidAtom = XInternAtom(display, "EDID", 1);
                var list = XRRGetMonitors(display, XDefaultRootWindow(display), 1, out var count);
                if (list == 0)
                    return result;
                var size = Marshal.SizeOf<MonitorInfo>();
                for (var i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<MonitorInfo>(list + i * size);
                    if (info.Width <= 0 || info.Height <= 0)
                        continue;
                    var atom = XGetAtomName(display, info.Name);
                    var name = Marshal.PtrToStringUTF8(atom) ?? $"X11-{i}";
                    if (atom != 0)
                        XFree(atom);
                    string? id = null;
                    if (edidAtom != 0 && info.OutputCount > 0)
                        id = ReadEdid(display, Marshal.ReadIntPtr(info.Outputs), edidAtom);
                    result.Add(new WatchedMonitor(name, id, info.X, info.Y, info.Width, info.Height));
                }

                XRRFreeMonitors(list);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return result;
    }

    private static string? ReadEdid(nint display, nint output, nint atom)
    {
        if (XRRGetOutputProperty(display, output, atom, 0, 32, 0, 0, 0, out _, out var format, out var items, out _, out var data) != 0
            || data == 0)
            return null;
        try
        {
            if (format != 8 || items < 128)
                return null;
            var bytes = new byte[128];
            Marshal.Copy(data, bytes, 0, 128);
            return MonitorIdentity.FromEdid(bytes);
        }
        finally
        {
            XFree(data);
        }
    }

    /// <summary>Calls back on every RandR change. Returns false when X11 is unavailable.</summary>
    public static bool Watch(Action changed)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return false;
        try
        {
            var display = XOpenDisplay(0);
            if (display == 0)
                return false;
            if (XRRQueryExtension(display, out _, out _) == 0)
            {
                XCloseDisplay(display);
                return false;
            }

            // Screen, CRTC, output and resource change notifications.
            XRRSelectInput(display, XDefaultRootWindow(display), 0x1 | 0x2 | 0x4 | 0x40);
            new Thread(() =>
            {
                var buffer = new byte[256];
                while (true)
                {
                    XNextEvent(display, buffer);
                    changed();
                }
            }) { IsBackground = true, Name = "XRandR" }.Start();
            return true;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
