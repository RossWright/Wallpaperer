using System.Diagnostics;
using Wallpaperer.Models;
using Wallpaperer.Services;

namespace Wallpaperer.Watcher;

/// <summary>The window's side of the watcher.</summary>
public interface ILayoutMemory
{
    /// <summary>Whether the user turned the watcher on. Only <see cref="SetEnabledAsync"/> changes it.</summary>
    bool IsEnabled { get; }

    /// <summary>Whether the watcher shows its icon. On by default, and independent of <see cref="IsEnabled"/>.</summary>
    bool ShowsTrayIcon { get; }

    /// <returns>False when the watcher was turned on but has no wallpaper for these monitors yet.</returns>
    Task<bool> SetEnabledAsync(bool enabled, IReadOnlyList<MonitorDevice> drawn);

    Task SetTrayIconVisibleAsync(bool visible);

    Task RememberAsync(IReadOnlyList<MonitorDevice> drawn, string appliedPath);

    /// <summary>Lets a running watcher settle the wallpaper for the new layout.</summary>
    Task SyncAsync();
}

public interface IWatcherControl
{
    Task StartAsync(string directory);

    Task StopAsync(string directory);
}

public sealed class LayoutMemory(
    LayoutStore store,
    IWatchedMonitors monitors,
    ICurrentWallpaperSource current,
    string wallpaperDirectory,
    IWatcherControl control) : ILayoutMemory
{
    // Keeps an apply and a change of the setting from interleaving.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static LayoutMemory CreateDefault() => new(
        new LayoutStore(LayoutStore.DefaultDirectory()),
        WatcherHost.CreateMonitors(),
        OperatingSystem.IsWindows() ? new WindowsCurrentWallpaperSource() : new GnomeCurrentWallpaperSource(new SystemProcessRunner()),
        WallpaperComposer.DefaultDirectory(),
        new WatcherLauncher.Control());

    public bool IsEnabled => store.WatcherEnabled;

    public bool ShowsTrayIcon => store.TrayIconVisible;

    public async Task<bool> SetEnabledAsync(bool enabled, IReadOnlyList<MonitorDevice> drawn)
    {
        await _gate.WaitAsync();
        try
        {
            if (!enabled)
            {
                store.SetWatcherEnabled(false);
                await control.StopAsync(store.Directory);
                return true;
            }

            var adopted = false;
            try
            {
                adopted = await Task.Run(() => AdoptAsync(drawn));
            }
            catch (Exception exception)
            {
                // The next apply will be remembered.
                Trace.WriteLine("Could not adopt the current wallpaper: " + exception.Message);
            }

            store.SetWatcherEnabled(true);
            try
            {
                await control.StartAsync(store.Directory);
            }
            catch
            {
                store.SetWatcherEnabled(false);
                try
                {
                    await control.StopAsync(store.Directory);
                }
                catch (Exception exception)
                {
                    Trace.WriteLine("Could not clean up the watcher: " + exception.Message);
                }

                throw;
            }

            return adopted;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Remembers the wallpaper on the desktop when Wallpaperer made it for this layout.</summary>
    private async Task<bool> AdoptAsync(IReadOnlyList<MonitorDevice> drawn)
    {
        var showing = (await current.ReadAsync(CancellationToken.None)).Desktop;
        if (string.IsNullOrWhiteSpace(showing.Path) || !File.Exists(showing.Path))
            return false;
        var path = Path.GetFullPath(showing.Path);
        var watched = await monitors.ReadAsync(CancellationToken.None);
        if (watched.Count == 0)
            return false;

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool Same(string other) => string.Equals(path, Path.GetFullPath(other), comparison);

        var state = store.Load();
        var plan = LayoutMatching.Choose(state.Setups, watched);
        if (plan is not null)
        {
            // Already in step with what was remembered, which may cover more monitors than are here now.
            var inStep = plan.IsOriginal
                ? Same(plan.Setup.AppliedPath) || Same(store.PathOf(plan.Setup.ImageFile))
                : Same(store.PathOf($"layout-{LayoutMatching.Fingerprint(watched, plan.Setup.Id)}.jpg"));
            if (inStep)
                return true;
        }

        if (WallpaperHistory.IsSavedWallpaper(path, wallpaperDirectory)
            && string.Equals(showing.Options, "spanned", StringComparison.OrdinalIgnoreCase)
            && LayoutMatching.Pair(drawn, watched) is { } paired)
        {
            var canvas = SpanLayout.Measure(drawn);
            if (ImageDimensions.TryRead(path) == (canvas.Width, canvas.Height))
            {
                await store.RecordAsync(path, paired, CancellationToken.None);
                return true;
            }
        }

        // A remembered wallpaper left over from another layout is put right by the watcher.
        return plan is not null && store.Manages(state, path);
    }

    public async Task SetTrayIconVisibleAsync(bool visible)
    {
        await _gate.WaitAsync();
        try
        {
            store.SetTrayIconVisible(visible);
            if (!store.WatcherEnabled)
                return;
            await LocalChannel.SendAsync(store.Directory, WatcherLauncher.WatcherRole, "icon", TimeSpan.FromSeconds(5));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RememberAsync(IReadOnlyList<MonitorDevice> drawn, string appliedPath)
    {
        await _gate.WaitAsync();
        try
        {
            if (!store.WatcherEnabled)
                return;
            var watched = await monitors.ReadAsync(CancellationToken.None);
            if (LayoutMatching.Pair(drawn, watched) is not { } paired)
                return;
            await Task.Run(() => store.RecordAsync(appliedPath, paired, CancellationToken.None));
        }
        catch (Exception exception)
        {
            // The wallpaper itself was applied; remembering it is best effort.
            Trace.WriteLine("Could not remember the layout: " + exception.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task SyncAsync() =>
        LocalChannel.SendAsync(store.Directory, WatcherLauncher.WatcherRole, "sync", TimeSpan.FromSeconds(20));
}
