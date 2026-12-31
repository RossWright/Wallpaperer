using System.Runtime.InteropServices;
using Tmds.DBus.Protocol;
using Wallpaperer.Services;

namespace Wallpaperer.Watcher;

public sealed record TrayItem(string Label, Action Run);

public static class WatcherHost
{
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(3);

    public static IWatchedMonitors CreateMonitors() =>
        OperatingSystem.IsWindows() ? new WindowsMonitors() : new LinuxMonitors(new SystemProcessRunner());

    public static IReadOnlyList<TrayItem> Menu(Action open, Action quit) =>
    [
        new("Open Wallpaperer", open),
        new("Quit", quit),
    ];

    public static void Run()
    {
        var store = new LayoutStore(LayoutStore.DefaultDirectory());
        if (!store.WatcherEnabled)
            return;
        using var stop = new CancellationTokenSource();
        LayoutWatcher? watcher = null;
        Func<Task> applyIcon = () => Task.CompletedTask;

        async Task<string> Handle(string request)
        {
            switch (request)
            {
                case "sync" when watcher is not null:
                    await watcher.SyncAsync().WaitAsync(stop.Token);
                    return "ok";
                case "icon":
                    await applyIcon();
                    return "ok";
                case "quit":
                    _ = Task.Delay(100).ContinueWith(_ => stop.Cancel(), TaskScheduler.Default);
                    return "ok";
                default:
                    return "unknown";
            }
        }

        var channel = LocalChannel.TryHost(store.Directory, WatcherLauncher.WatcherRole, Handle);
        if (channel is null)
        {
            // Another process may only have been probing the lock.
            Thread.Sleep(300);
            channel = LocalChannel.TryHost(store.Directory, WatcherLauncher.WatcherRole, Handle);
        }

        if (channel is null)
            return;

        using (channel)
        {
            // It may have been turned off while this process was starting.
            if (!store.WatcherEnabled)
                return;
            void Open() => _ = OpenWindowAsync(store.Directory);
            if (OperatingSystem.IsWindows())
                RunWindows(store, stop, Open, w => watcher = w, apply => applyIcon = apply);
            else
                RunLinuxAsync(store, stop, Open, w => watcher = w, apply => applyIcon = apply).GetAwaiter().GetResult();
        }
    }

    private static async Task OpenWindowAsync(string directory)
    {
        try
        {
            if (await LocalChannel.SendAsync(directory, WatcherLauncher.WindowRole, "show", TimeSpan.FromSeconds(3)) != "ok")
                WatcherLauncher.Start();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Wallpaperer watcher: " + exception.Message);
        }
    }

    private static Func<IReadOnlyList<WatchedMonitor>, CancellationToken, Task> Applier(LayoutSwitcher switcher) =>
        async (present, token) =>
        {
            if (await switcher.ApplyAsync(present, token) is not null)
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        };

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RunWindows(LayoutStore store, CancellationTokenSource stop, Action open, Action<LayoutWatcher> ready, Action<Func<Task>> setApplyIcon)
    {
        WindowsMonitors.UsePhysicalPixels();
        var switcher = new LayoutSwitcher(store, new WindowsWallpaperApplier(), new WindowsCurrentWallpaperSource());
        // Polling also catches rearrangements that raise no display-change message.
        var watcher = new LayoutWatcher(new WindowsMonitors(), Applier(switcher), SettleDelay, TimeSpan.FromSeconds(10));
        ready(watcher);
        var tray = new WindowsTray(Menu(() =>
        {
            WindowsTray.PassForeground();
            open();
        }, stop.Cancel), watcher.Notify, store.TrayIconVisible);
        setApplyIcon(() =>
        {
            tray.SetVisible(store.TrayIconVisible);
            return Task.CompletedTask;
        });
        using var registration = stop.Token.Register(tray.Close);
        var loop = Task.Run(() => watcher.RunAsync(stop.Token));
        tray.Run();
        stop.Cancel();
        loop.Wait(TimeSpan.FromSeconds(5));
    }

    private static async Task RunLinuxAsync(LayoutStore store, CancellationTokenSource stop, Action open, Action<LayoutWatcher> ready, Action<Func<Task>> setApplyIcon)
    {
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; stop.Cancel(); });

        // busctl and gsettings must not sit on a stuck session bus during login.
        var processes = new SystemProcessRunner(TimeSpan.FromSeconds(8));
        var monitors = new LinuxMonitors(processes);
        var switcher = new LayoutSwitcher(store, new GnomeWallpaperApplier(processes), new GnomeCurrentWallpaperSource(processes));
        var address = DBusAddress.Session;

        // At login the compositor can come up after autostart.
        for (var i = 0; i < 10 && (await monitors.ReadAsync(stop.Token)).Count == 0; i++)
            await Task.Delay(2000);

        var watcher = new LayoutWatcher(monitors, Applier(switcher), SettleDelay);
        ready(watcher);

        DBusConnection? bus = null;
        var listening = false;
        if (monitors.UsesMutter && address is not null)
        {
            try
            {
                bus = new DBusConnection(address);
                await bus.ConnectAsync();
                await bus.WatchSignalAsync("org.gnome.Mutter.DisplayConfig", "/org/gnome/Mutter/DisplayConfig",
                    "org.gnome.Mutter.DisplayConfig", "MonitorsChanged",
                    (Notification n) => { if (n.Type == NotificationType.Value) watcher.Notify(); },
                    ObserverFlags.None, false, null);
                _ = bus.DisconnectedAsync().ContinueWith(_ => stop.Cancel(), TaskScheduler.Default);
                listening = true;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("Wallpaperer watcher: " + exception.Message);
            }
        }

        if (!listening)
            listening = XRandr.Watch(watcher.Notify);
        if (!listening)
            _ = PollAsync(watcher, stop.Token);

        var trayGate = new SemaphoreSlim(1, 1);
        LinuxTray? tray = null;
        async Task ApplyIcon()
        {
            await trayGate.WaitAsync();
            try
            {
                if (stop.IsCancellationRequested)
                    return;
                if (store.TrayIconVisible)
                {
                    if (tray is null && address is not null)
                    {
                        try
                        {
                            tray = new LinuxTray(address, Menu(open, stop.Cancel));
                            await tray.ShowAsync();
                        }
                        catch (Exception exception)
                        {
                            Console.Error.WriteLine("Wallpaperer tray: " + exception.Message);
                            tray?.Dispose();
                            tray = null;
                        }
                    }
                }
                else
                {
                    tray?.Dispose();
                    tray = null;
                }
            }
            finally
            {
                trayGate.Release();
            }
        }

        setApplyIcon(ApplyIcon);
        await ApplyIcon();

        await watcher.RunAsync(stop.Token);
        tray?.Dispose();
        bus?.Dispose();
    }

    private static async Task PollAsync(LayoutWatcher watcher, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
                watcher.Notify();
        }
        catch (OperationCanceledException)
        {
        }
    }
}
