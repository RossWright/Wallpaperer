using System.Text;
using SkiaSharp;
using Wallpaperer.Models;
using Wallpaperer.Services;
using Wallpaperer.ViewModels;
using Wallpaperer.Watcher;

namespace Wallpaperer.Tests;

public sealed class LayoutWatcherTests : IDisposable
{
    private static readonly WatchedMonitor Left = new("DP-1", "serial-a", 0, 0, 40, 20);
    private static readonly WatchedMonitor Right = new("DP-2", "serial-b", 40, 0, 40, 20);
    private static readonly WatchedMonitor RightAlone = Right with { X = 0 };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
    private readonly LayoutStore _store;
    private readonly FakeDesktop _desktop = new();
    private readonly LayoutSwitcher _switcher;

    public LayoutWatcherTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new LayoutStore(Path.Combine(_directory, "layouts"));
        _switcher = new LayoutSwitcher(_store, _desktop, _desktop);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class FakeDesktop : IWallpaperApplier, ICurrentWallpaperSource
    {
        public string? Path;
        public int Applied;

        public Task ApplyAsync(string imagePath, CancellationToken cancellationToken)
        {
            Path = imagePath;
            Applied++;
            return Task.CompletedTask;
        }

        public Task<CurrentWallpapers> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new CurrentWallpapers(new WallpaperPicture(Path, "spanned")));
    }

    private sealed class FakeMonitors(params WatchedMonitor[] monitors) : IWatchedMonitors
    {
        public WatchedMonitor[] Monitors = monitors;

        public Task<IReadOnlyList<WatchedMonitor>> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WatchedMonitor>>(Monitors);
    }

    private async Task<string> Apply(WatchedMonitor[] monitors, params SKColor[] colors)
    {
        var path = Path.Combine(_directory, $"applied-{Guid.NewGuid():n}.jpg");
        var devices = monitors.Select(m => m.ToDevice()).ToList();
        var placements = monitors.Select((m, i) => new ImagePlacement(null, [m.Connector], Color: (uint)colors[i])).ToList();
        using (var bitmap = WallpaperComposer.Render(devices, placements, default))
        using (var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95))
            File.WriteAllBytes(path, data.ToArray());
        _desktop.Path = path;
        await _store.RecordAsync(path, LayoutMatching.Pair(devices, monitors)!, default);
        return path;
    }

    private static void AssertColor(SKColor expected, string? path, int x = 20, int y = 10)
    {
        using var bitmap = SKBitmap.Decode(path);
        var actual = bitmap.GetPixel(x, y);
        Assert.True(Math.Abs(expected.Red - actual.Red) < 12 && Math.Abs(expected.Green - actual.Green) < 12
            && Math.Abs(expected.Blue - actual.Blue) < 12, $"Expected {expected}, got {actual}");
    }

    [Fact]
    public async Task Shows_the_remaining_monitors_image_and_restores_the_original()
    {
        var original = await Apply([Left, Right], SKColors.Red, SKColors.Blue);

        Assert.Null(await _switcher.ApplyAsync([Left, Right], default));

        var single = await _switcher.ApplyAsync([RightAlone], default);
        Assert.Equal((40, 20), ImageDimensions.TryRead(single!));
        AssertColor(SKColors.Blue, single);
        Assert.Null(await _switcher.ApplyAsync([RightAlone], default));

        Assert.Equal(original, await _switcher.ApplyAsync([Left, Right], default));
    }

    [Fact]
    public async Task Follows_hardware_identity_when_connectors_are_renamed()
    {
        await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        AssertColor(SKColors.Blue, await _switcher.ApplyAsync([RightAlone with { Connector = "DP-1" }], default));
    }

    [Fact]
    public async Task Falls_back_to_the_connector_without_identity()
    {
        await Apply([Left with { HardwareId = null }, Right with { HardwareId = null }], SKColors.Red, SKColors.Blue);
        AssertColor(SKColors.Blue, await _switcher.ApplyAsync([RightAlone with { HardwareId = null }], default));
    }

    [Fact]
    public async Task Falls_back_to_the_connector_for_duplicate_identities()
    {
        await Apply([Left, Right with { HardwareId = "serial-a" }], SKColors.Red, SKColors.Blue);
        AssertColor(SKColors.Blue, await _switcher.ApplyAsync([RightAlone with { HardwareId = "serial-a" }], default));
    }

    [Fact]
    public async Task A_newer_setup_of_identical_monitors_replaces_an_older_one_after_a_rename()
    {
        await Apply([Left with { Connector = "DP-0" }], SKColors.Green);
        var twin = Right with { HardwareId = "serial-a" };
        await Apply([Left, twin], SKColors.Red, SKColors.Blue);

        AssertColor(SKColors.Red, await _switcher.ApplyAsync([Left], default));
        AssertColor(SKColors.Blue, await _switcher.ApplyAsync([twin with { X = 0 }], default));

        var full = _desktop.Path;
        var single = await Apply([Left], SKColors.White);
        _desktop.Path = full;
        Assert.Equal(single, await _switcher.ApplyAsync([Left], default));
    }

    [Fact]
    public async Task Ignores_empty_and_unknown_layouts()
    {
        await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        Assert.Null(await _switcher.ApplyAsync([], default));
        Assert.Null(await _switcher.ApplyAsync([new WatchedMonitor("DP-1", "projector", 0, 0, 40, 20)], default));
        Assert.Equal(0, _desktop.Applied);
    }

    [Fact]
    public async Task Leaves_a_wallpaper_chosen_elsewhere()
    {
        await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        _desktop.Path = Path.Combine(_directory, "other.jpg");
        Assert.Null(await _switcher.ApplyAsync([RightAlone], default));
    }

    [Fact]
    public async Task Restores_from_its_own_copy_when_the_original_is_gone()
    {
        File.Delete(await Apply([Left, Right], SKColors.Red, SKColors.Blue));
        await _switcher.ApplyAsync([RightAlone], default);
        var restored = await _switcher.ApplyAsync([Left, Right], default);
        AssertColor(SKColors.Red, restored);
        AssertColor(SKColors.Blue, restored, 60);
        Assert.Null(await _switcher.ApplyAsync([Left, Right], default));
    }

    [Fact]
    public async Task Rearranges_monitors_and_fills_a_changed_resolution()
    {
        await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        var swapped = await _switcher.ApplyAsync([RightAlone, Left with { X = 40 }], default);
        AssertColor(SKColors.Blue, swapped);
        AssertColor(SKColors.Red, swapped, 60);

        var larger = await _switcher.ApplyAsync([RightAlone with { Width = 80, Height = 60 }], default);
        AssertColor(SKColors.Blue, larger, 2, 2);
        AssertColor(SKColors.Blue, larger, 77, 57);
    }

    [Fact]
    public async Task Keeps_the_full_setup_when_a_single_monitor_gets_its_own()
    {
        var full = await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        var single = await Apply([RightAlone], SKColors.Green);

        Assert.Equal(full, await _switcher.ApplyAsync([Left, Right], default));
        Assert.Equal(single, await _switcher.ApplyAsync([RightAlone], default));

        await Apply([Left, Right], SKColors.White, SKColors.White);
        Assert.Single(_store.Load().Setups);
        Assert.Single(Directory.GetFiles(_store.Directory, "*.jpg"));
    }

    [Fact]
    public void Pairs_window_and_watcher_monitors_across_scales()
    {
        MonitorDevice[] drawn = [new("b@80,0", "b", 80, 0, 80, 40, 1, false, 80, 40), new("a@0,0", "a", 0, 0, 80, 40, 1, false, 80, 40)];
        var paired = LayoutMatching.Pair(drawn, [Left, Right])!;
        Assert.Equal(Right, paired[0].Monitor);
        Assert.Equal(80, paired[0].Left);
        Assert.Equal(Left, paired[1].Monitor);
        Assert.Null(LayoutMatching.Pair(drawn, [Left]));
    }

    [Fact]
    public void Stores_outside_folders_that_reinstalls_remove()
    {
        Assert.Equal(Path.Combine("roaming", "Wallpaperer", "layouts"), LayoutStore.ChooseDirectory(true, null, "roaming", "local"));
        Assert.Equal(Path.Combine("common", "layouts"), LayoutStore.ChooseDirectory(false, "common", "roaming", "local"));
        Assert.Equal(Path.Combine("local", "wallpaperer", "layouts"), LayoutStore.ChooseDirectory(false, null, "roaming", "local"));
    }

    [Fact]
    public void Reads_identity_from_edid_in_sysfs()
    {
        var edid = new byte[128];
        new byte[] { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 }.CopyTo(edid, 0);
        edid[8] = 0x4C;
        edid[75] = 0xFF;
        Encoding.ASCII.GetBytes("ABC123\n      ").CopyTo(edid, 77);
        var output = Directory.CreateDirectory(Path.Combine(_directory, "drm", "card1-HDMI-A-1")).FullName;
        File.WriteAllText(Path.Combine(output, "status"), "connected\n");
        File.WriteAllBytes(Path.Combine(output, "edid"), edid);

        var ids = MonitorIdentity.ReadSysfs(Path.Combine(_directory, "drm"));
        Assert.StartsWith("edid:4C", ids["HDMI-1"]);
        Assert.EndsWith(":ABC123", ids["HDMI-1"]);
        Assert.Null(MonitorIdentity.FromEdid(new byte[128]));
    }

    [Fact]
    public void Reads_mutter_monitors_with_identity()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mutter-current.json"));
        var monitors = LinuxMonitors.FromMutter(json, new Dictionary<string, string>());
        Assert.Equal(4, monitors.Count);
        Assert.All(monitors, m => Assert.StartsWith("mutter:", m.HardwareId));
    }

    [Fact]
    public void Builds_launch_and_autostart_commands()
    {
        Assert.Equal(["/opt/W.AppImage"], WatcherLauncher.Command("/tmp/.mount/Wallpaperer", "/opt/W.AppImage", "/tmp/.mount/"));
        Assert.Equal(["/usr/bin/dotnet", Path.Combine("/src", "Wallpaperer.dll")], WatcherLauncher.Command("/usr/bin/dotnet", null, "/src"));
        var launcher = "/home/me/.local/share/wallpaperer/start-watcher";
        var entry = WatcherLauncher.DesktopEntry(launcher);
        Assert.Contains($"Exec={launcher}\n", entry);
        Assert.Contains($"TryExec={launcher}\n", entry);
        Assert.Contains("StartupNotify=false\n", entry);
        Assert.DoesNotContain("--watch", entry);
        Assert.DoesNotContain("/bin/Debug/", entry);
    }

    [Fact]
    public void Autostart_launcher_exits_when_the_binary_is_gone()
    {
        var enabled = Path.Combine(_directory, "watcher-enabled");
        File.WriteAllText(enabled, "");
        var missing = Path.Combine(_directory, "gone", "Wallpaperer");
        var script = WatcherLauncher.LauncherScript([missing], enabled);
        Assert.Contains(missing, script);
        Assert.DoesNotContain("bin/Debug", WatcherLauncher.DesktopEntry(WatcherLauncher.LauncherPath()));

        var path = Path.Combine(_directory, "start-watcher");
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var start = new System.Diagnostics.ProcessStartInfo("/bin/sh", path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        Assert.True(process.WaitForExit(3000), "The login launcher blocked instead of exiting.");
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void Mutter_reads_give_up_instead_of_waiting_out_a_login()
    {
        Assert.Contains("--timeout=5", LinuxMonitors.MutterStateArguments);
    }

    [Fact]
    public async Task Watcher_process_runner_returns_when_a_helper_hangs()
    {
        var runner = new SystemProcessRunner(TimeSpan.FromMilliseconds(400));
        var started = DateTime.UtcNow;
        var result = await runner.RunAsync("sleep", ["30"], default);
        Assert.Equal(124, result.ExitCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Watcher_acts_once_after_a_burst_of_changes()
    {
        var monitors = new FakeMonitors(Left, Right);
        var seen = new List<int>();
        var watcher = new LayoutWatcher(monitors, (present, _) =>
        {
            lock (seen) seen.Add(present.Count);
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(150));
        using var stop = new CancellationTokenSource();
        var loop = watcher.RunAsync(stop.Token);
        await watcher.SyncAsync();

        monitors.Monitors = [];
        watcher.Notify();
        await Task.Delay(50);
        monitors.Monitors = [RightAlone];
        watcher.Notify();
        watcher.Notify();
        await Task.Delay(600);
        watcher.Notify();
        await watcher.SyncAsync();

        lock (seen) Assert.Equal([2, 1], seen);
        stop.Cancel();
        await loop;
    }

    [Fact]
    public async Task Channel_allows_one_host_and_answers_requests()
    {
        Assert.Null(await LocalChannel.SendAsync(_directory, "t", "sync", TimeSpan.FromSeconds(1)));
        using (var host = LocalChannel.TryHost(_directory, "t", r => Task.FromResult("got " + r)))
        {
            Assert.NotNull(host);
            Assert.Null(LocalChannel.TryHost(_directory, "t", r => Task.FromResult("")));
            Assert.Equal("got sync", await LocalChannel.SendAsync(_directory, "t", "sync", TimeSpan.FromSeconds(5)));
            Assert.Equal("got quit", await LocalChannel.SendAsync(_directory, "t", "quit", TimeSpan.FromSeconds(5)));
        }

        Assert.False(LocalChannel.IsHosted(_directory, "t"));
    }

    private sealed class FakeControl : IWatcherControl
    {
        public int Started;
        public int Stopped;
        public bool Fail;

        public Task StartAsync(string directory)
        {
            if (Fail)
                throw new InvalidOperationException("no luck");
            Started++;
            return Task.CompletedTask;
        }

        public Task StopAsync(string directory)
        {
            Stopped++;
            return Task.CompletedTask;
        }
    }

    private static readonly MonitorDevice[] Desk = [Left.ToDevice(), Right.ToDevice()];

    private string SaveWallpaper(string name, params WatchedMonitor[] monitors)
    {
        var path = Path.Combine(_directory, name);
        var devices = monitors.Select(m => m.ToDevice()).ToList();
        using var bitmap = WallpaperComposer.Render(devices, [new ImagePlacement(null, [monitors[0].Connector], Color: 0xFFFF0000)], default);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        File.WriteAllBytes(path, data.ToArray());
        _desktop.Path = path;
        return path;
    }

    [Fact]
    public async Task Watcher_is_off_by_default_and_applying_does_not_turn_it_on()
    {
        var control = new FakeControl();
        var memory = new LayoutMemory(_store, new FakeMonitors(Left, Right), _desktop, _directory, control);
        Assert.False(memory.IsEnabled);

        await memory.RememberAsync(Desk, SaveWallpaper("wallpaperer-1.jpg", Left, Right));
        Assert.False(memory.IsEnabled);
        Assert.Equal(0, control.Started);
        Assert.Empty(_store.Load().Setups);
    }

    [Fact]
    public async Task Turning_on_adopts_the_current_wallpaper_and_turning_off_stops()
    {
        var control = new FakeControl();
        var memory = new LayoutMemory(_store, new FakeMonitors(Left, Right), _desktop, _directory, control);
        var path = SaveWallpaper("wallpaperer-1.jpg", Left, Right);

        Assert.True(await memory.SetEnabledAsync(true, Desk));
        Assert.True(new LayoutStore(_store.Directory).WatcherEnabled);
        Assert.Equal(1, control.Started);
        Assert.Equal(path, Assert.Single(_store.Load().Setups).AppliedPath);
        AssertColor(SKColors.Red, await _switcher.ApplyAsync([Left], default));

        var next = SaveWallpaper("wallpaperer-2.jpg", Left, Right);
        await memory.RememberAsync(Desk, next);
        Assert.Equal(next, Assert.Single(_store.Load().Setups).AppliedPath);
        Assert.Equal(1, control.Started);

        await memory.SetEnabledAsync(false, Desk);
        Assert.False(memory.IsEnabled);
        Assert.Equal(1, control.Stopped);
    }

    [Fact]
    public async Task Turning_on_again_keeps_the_larger_setup()
    {
        await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        await _switcher.ApplyAsync([RightAlone], default);
        var memory = new LayoutMemory(_store, new FakeMonitors(RightAlone), _desktop, _directory, new FakeControl());

        Assert.True(await memory.SetEnabledAsync(true, [RightAlone.ToDevice()]));
        Assert.Equal(2, Assert.Single(_store.Load().Setups).Monitors.Count);
    }

    [Fact]
    public async Task Turning_on_adopts_a_wallpaper_applied_while_off()
    {
        await Apply([Left, Right], SKColors.Red, SKColors.Blue);
        var path = SaveWallpaper("wallpaperer-1.jpg", Left, Right);
        var memory = new LayoutMemory(_store, new FakeMonitors(Left, Right), _desktop, _directory, new FakeControl());

        Assert.True(await memory.SetEnabledAsync(true, Desk));
        Assert.Equal(path, Assert.Single(_store.Load().Setups).AppliedPath);
    }

    [Theory]
    [InlineData("other.jpg", 2)]
    [InlineData("wallpaperer-1.jpg", 1)]
    public async Task Turning_on_skips_wallpapers_it_cannot_use(string name, int count)
    {
        SaveWallpaper(name, new[] { Left, Right }[..count]);
        var control = new FakeControl();
        var memory = new LayoutMemory(_store, new FakeMonitors(Left, Right), _desktop, _directory, control);

        Assert.False(await memory.SetEnabledAsync(true, Desk));
        Assert.True(memory.IsEnabled);
        Assert.Equal(1, control.Started);
        Assert.Empty(_store.Load().Setups);
    }

    [Fact]
    public async Task Failed_start_leaves_the_watcher_off()
    {
        var control = new FakeControl { Fail = true };
        var memory = new LayoutMemory(_store, new FakeMonitors(Left, Right), _desktop, _directory, control);
        await Assert.ThrowsAsync<InvalidOperationException>(() => memory.SetEnabledAsync(true, Desk));
        Assert.False(memory.IsEnabled);
        Assert.Equal(1, control.Stopped);
    }

    [Fact]
    public void Tray_menu_has_open_and_quit()
    {
        var calls = new List<string>();
        var menu = WatcherHost.Menu(() => calls.Add("open"), () => calls.Add("quit"));
        Assert.Equal(["Open Wallpaperer", "Quit"], menu.Select(i => i.Label));
        foreach (var item in menu)
            item.Run();
        Assert.Equal(["open", "quit"], calls);
    }

    [Fact]
    public async Task Icon_is_on_by_default_and_hiding_it_does_not_stop_the_watcher()
    {
        var control = new FakeControl();
        var memory = new LayoutMemory(_store, new FakeMonitors(Left, Right), _desktop, _directory, control);
        Assert.True(memory.ShowsTrayIcon);
        Assert.True(new LayoutStore(_store.Directory).TrayIconVisible);

        await memory.SetEnabledAsync(true, Desk);
        await memory.SetTrayIconVisibleAsync(false);
        Assert.False(memory.ShowsTrayIcon);
        Assert.False(new LayoutStore(_store.Directory).TrayIconVisible);
        Assert.True(memory.IsEnabled);
        Assert.Equal(1, control.Started);
        Assert.Equal(0, control.Stopped);

        await memory.SetTrayIconVisibleAsync(true);
        Assert.True(memory.ShowsTrayIcon);
        Assert.True(memory.IsEnabled);
    }

    private sealed class FakeLayoutSource : IMonitorLayoutSource
    {
        public IReadOnlyList<MonitorDevice> Devices = [];

        public Task<MonitorLayout> LoadAsync(Avalonia.Controls.Screens? screens, MonitorDiscovery discovery, CancellationToken cancellationToken) =>
            Task.FromResult(new MonitorLayout(Devices, null));
    }

    private sealed class FakeMemory : ILayoutMemory
    {
        public List<(int Count, string Path)> Remembered = [];
        public int Synced;
        public bool IsEnabled { get; set; } = true;
        public bool ShowsTrayIcon { get; set; } = true;
        public bool Fail;

        public Task<bool> SetEnabledAsync(bool enabled, IReadOnlyList<MonitorDevice> drawn)
        {
            if (Fail)
                throw new InvalidOperationException("no luck");
            IsEnabled = enabled;
            return Task.FromResult(true);
        }

        public Task SetTrayIconVisibleAsync(bool visible)
        {
            ShowsTrayIcon = visible;
            return Task.CompletedTask;
        }

        public Task RememberAsync(IReadOnlyList<MonitorDevice> drawn, string appliedPath)
        {
            Remembered.Add((drawn.Count, appliedPath));
            return Task.CompletedTask;
        }

        public Task SyncAsync()
        {
            Synced++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Window_remembers_applies_and_resets_when_the_layout_changes()
    {
        var source = new FakeLayoutSource { Devices = [Left.ToDevice(), Right.ToDevice()] };
        var memory = new FakeMemory();
        var viewModel = new MainWindowViewModel(source, _desktop, new ThumbnailCache(_directory),
            new UiSettingsStore(Path.Combine(_directory, "ui.json"), null), _desktop,
            wallpaperDirectory: _directory, layouts: memory);
        await viewModel.ReloadMonitorsAsync(null);

        await viewModel.ApplyScreenColorAsync(viewModel.Monitors[0], 0xFFFF0000);
        await viewModel.ApplyCommand.ExecuteAsync(null);
        Assert.Equal([(2, _desktop.Path!)], memory.Remembered);

        await viewModel.ReloadMonitorsAsync(null);
        Assert.Equal(0, memory.Synced);

        await viewModel.ApplyScreenColorAsync(viewModel.Monitors[1], 0xFF00FF00);
        source.Devices = [RightAlone.ToDevice()];
        await viewModel.ReloadMonitorsAsync(null);
        Assert.Equal(1, memory.Synced);
        Assert.False(viewModel.ApplyCommand.CanExecute(null));
        viewModel.Shutdown();
    }

    [Fact]
    public async Task Window_toggles_the_watcher()
    {
        var source = new FakeLayoutSource { Devices = Desk };
        var memory = new FakeMemory { IsEnabled = false };
        var viewModel = new MainWindowViewModel(source, _desktop, new ThumbnailCache(_directory),
            new UiSettingsStore(Path.Combine(_directory, "ui.json"), null), _desktop,
            wallpaperDirectory: _directory, layouts: memory);
        await viewModel.ReloadMonitorsAsync(null);
        Assert.False(viewModel.WatcherEnabled);
        Assert.False(viewModel.ShowTrayIconSetting);
        Assert.True(viewModel.TrayIconVisible);
        Assert.Equal("Keep per-monitor wallpapers", viewModel.WatcherLabel);
        Assert.Equal(OperatingSystem.IsWindows() ? "Show tray icon" : "Show top bar icon", viewModel.TrayIconLabel);

        source.Devices = [RightAlone.ToDevice()];
        await viewModel.ReloadMonitorsAsync(null);
        Assert.Equal(0, memory.Synced);

        memory.Fail = true;
        await viewModel.ToggleWatcherCommand.ExecuteAsync(null);
        Assert.False(viewModel.WatcherEnabled);
        Assert.False(viewModel.ShowTrayIconSetting);
        Assert.Contains("no luck", viewModel.Status);

        memory.Fail = false;
        await viewModel.ToggleWatcherCommand.ExecuteAsync(null);
        Assert.True(viewModel.WatcherEnabled && memory.IsEnabled);
        Assert.True(viewModel.ShowTrayIconSetting);
        await viewModel.ToggleWatcherCommand.ExecuteAsync(null);
        Assert.False(viewModel.WatcherEnabled || memory.IsEnabled);
        Assert.False(viewModel.ShowTrayIconSetting);

        await viewModel.ToggleTrayIconCommand.ExecuteAsync(null);
        Assert.False(viewModel.TrayIconVisible || memory.ShowsTrayIcon);
        Assert.False(viewModel.WatcherEnabled);
        await viewModel.ToggleTrayIconCommand.ExecuteAsync(null);
        Assert.True(viewModel.TrayIconVisible && memory.ShowsTrayIcon);
        viewModel.Shutdown();
    }
}
